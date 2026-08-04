using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.ViewManagement;

namespace AIPromptManager.Presentation;

internal enum AppMotionOutcome
{
    Completed,
    SkippedByPreference,
    Superseded,
    Cancelled
}

internal static class AppMotion
{
    internal const int FastDurationMilliseconds = 83;
    internal const int StandardDurationMilliseconds = 167;
    internal const int EmphasizedDurationMilliseconds = 250;

    internal const double CardOffset = 4d;
    internal const double PageOffset = 8d;
    internal const double PanelOffset = 24d;

    private static readonly object ActiveAnimationsGate = new();
    private static readonly Dictionary<FrameworkElement, ActiveAnimation>
        ActiveAnimations = new();
    private static readonly ConditionalWeakTable<FrameworkElement, TranslateTransform>
        MotionTransforms = new();

    internal static bool AreAnimationsEnabled
    {
        get
        {
            try
            {
                return new UISettings().AnimationsEnabled;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static void SetVisualState(
        FrameworkElement element,
        double opacity,
        double translateX = 0d,
        double translateY = 0d)
    {
        ArgumentNullException.ThrowIfNull(element);
        VerifyUiThread(element);

        Supersede(element);
        TranslateTransform transform = GetOrCreateTranslateTransform(element);
        element.Opacity = opacity;
        transform.X = translateX;
        transform.Y = translateY;
    }

    internal static Task<AppMotionOutcome> AnimateAsync(
        FrameworkElement element,
        double targetOpacity,
        double targetTranslateX = 0d,
        double targetTranslateY = 0d,
        int durationMilliseconds = StandardDurationMilliseconds,
        bool isExit = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(element);
        VerifyUiThread(element);

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(AppMotionOutcome.Cancelled);
        }

        Supersede(element);

        TranslateTransform transform = GetOrCreateTranslateTransform(element);
        double currentOpacity = element.Opacity;
        double currentTranslateX = transform.X;
        double currentTranslateY = transform.Y;

        if (!AreAnimationsEnabled || durationMilliseconds <= 0)
        {
            element.Opacity = targetOpacity;
            transform.X = targetTranslateX;
            transform.Y = targetTranslateY;
            return Task.FromResult(AppMotionOutcome.SkippedByPreference);
        }

        CubicEase easing = new()
        {
            EasingMode = isExit ? EasingMode.EaseIn : EasingMode.EaseOut
        };

        Duration duration = new(TimeSpan.FromMilliseconds(durationMilliseconds));
        Storyboard storyboard = new();

        AddAnimation(
            storyboard,
            element,
            nameof(UIElement.Opacity),
            currentOpacity,
            targetOpacity,
            duration,
            easing);
        AddAnimation(
            storyboard,
            transform,
            nameof(TranslateTransform.X),
            currentTranslateX,
            targetTranslateX,
            duration,
            easing);
        AddAnimation(
            storyboard,
            transform,
            nameof(TranslateTransform.Y),
            currentTranslateY,
            targetTranslateY,
            duration,
            easing);

        TaskCompletionSource<AppMotionOutcome> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        ActiveAnimation active = new(
            storyboard,
            transform,
            element.DispatcherQueue,
            completion,
            targetOpacity,
            targetTranslateX,
            targetTranslateY);

        lock (ActiveAnimationsGate)
        {
            ActiveAnimations[element] = active;
        }

        EventHandler<object> completedHandler = (_, _) =>
            CompleteOnUiThread(
                element,
                active,
                AppMotionOutcome.Completed,
                applyTarget: true);
        active.CompletedHandler = completedHandler;
        storyboard.Completed += completedHandler;

        if (cancellationToken.CanBeCanceled)
        {
            CancellationTokenRegistration registration =
                cancellationToken.Register(
                    () => RequestCancellation(element, active));
            active.CancellationRegistration = registration;

            if (completion.Task.IsCompleted)
            {
                registration.Unregister();
                return completion.Task;
            }
        }

        lock (ActiveAnimationsGate)
        {
            if (active.IsTerminated)
            {
                return completion.Task;
            }

            active.HasStarted = true;
            storyboard.Begin();
        }

        return completion.Task;
    }

    internal static async Task<AppMotionOutcome> ShowAsync(
        FrameworkElement element,
        double fromTranslateX = 0d,
        double fromTranslateY = PageOffset,
        int durationMilliseconds = EmphasizedDurationMilliseconds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(element);
        VerifyUiThread(element);

        if (cancellationToken.IsCancellationRequested)
        {
            return AppMotionOutcome.Cancelled;
        }

        bool isReversing = HasActiveAnimation(element);
        element.Visibility = Visibility.Visible;

        if (!isReversing)
        {
            SetVisualState(element, 0d, fromTranslateX, fromTranslateY);
        }

        return await AnimateAsync(
            element,
            1d,
            durationMilliseconds: durationMilliseconds,
            cancellationToken: cancellationToken);
    }

    internal static Task<AppMotionOutcome> HideAsync(
        FrameworkElement element,
        double toTranslateX = 0d,
        double toTranslateY = 0d,
        int durationMilliseconds = StandardDurationMilliseconds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(element);
        VerifyUiThread(element);

        return AnimateAsync(
            element,
            0d,
            toTranslateX,
            toTranslateY,
            durationMilliseconds,
            isExit: true,
            cancellationToken);
    }

    internal static void Supersede(FrameworkElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        VerifyUiThread(element);

        ActiveAnimation? active = RemoveActiveAnimation(element);
        if (active is null)
        {
            return;
        }

        DetachCompletedHandler(active);

        double currentOpacity = element.Opacity;
        double currentTranslateX = active.Transform.X;
        double currentTranslateY = active.Transform.Y;

        active.CancellationRegistration.Unregister();

        try
        {
            active.Storyboard.Stop();
        }
        catch
        {
        }

        element.Opacity = currentOpacity;
        active.Transform.X = currentTranslateX;
        active.Transform.Y = currentTranslateY;
        active.Completion.TrySetResult(AppMotionOutcome.Superseded);
    }

    internal static void AbandonForTeardown(FrameworkElement element)
    {
        ArgumentNullException.ThrowIfNull(element);

        ActiveAnimation? active = RemoveActiveAnimation(element);
        if (active is null)
        {
            return;
        }

        DetachCompletedHandler(active);
        active.CancellationRegistration.Unregister();
        active.Completion.TrySetResult(AppMotionOutcome.Cancelled);
    }

    private static bool HasActiveAnimation(FrameworkElement element)
    {
        lock (ActiveAnimationsGate)
        {
            return ActiveAnimations.ContainsKey(element);
        }
    }

    private static ActiveAnimation? RemoveActiveAnimation(
        FrameworkElement element,
        ActiveAnimation? expected = null)
    {
        lock (ActiveAnimationsGate)
        {
            if (!ActiveAnimations.TryGetValue(
                    element,
                    out ActiveAnimation? active) ||
                (expected is not null && !ReferenceEquals(active, expected)))
            {
                return null;
            }

            ActiveAnimations.Remove(element);
            active.IsTerminated = true;
            return active;
        }
    }

    private static void CompleteOnUiThread(
        FrameworkElement element,
        ActiveAnimation active,
        AppMotionOutcome outcome,
        bool applyTarget)
    {
        if (RemoveActiveAnimation(element, active) is null)
        {
            return;
        }

        if (!active.DispatcherQueue.HasThreadAccess)
        {
            throw new InvalidOperationException(
                "AppMotion completion must run on the element UI thread.");
        }

        DetachCompletedHandler(active);

        double opacity = applyTarget
            ? active.TargetOpacity
            : element.Opacity;
        double translateX = applyTarget
            ? active.TargetTranslateX
            : active.Transform.X;
        double translateY = applyTarget
            ? active.TargetTranslateY
            : active.Transform.Y;

        active.CancellationRegistration.Unregister();

        try
        {
            active.Storyboard.Stop();
        }
        catch
        {
        }

        element.Opacity = opacity;
        active.Transform.X = translateX;
        active.Transform.Y = translateY;
        active.Completion.TrySetResult(outcome);
    }

    private static void RequestCancellation(
        FrameworkElement element,
        ActiveAnimation active)
    {
        if (active.DispatcherQueue.HasThreadAccess)
        {
            CompleteOnUiThread(
                element,
                active,
                AppMotionOutcome.Cancelled,
                applyTarget: false);
            return;
        }

        bool queued = active.DispatcherQueue.TryEnqueue(
            () => CompleteOnUiThread(
                element,
                active,
                AppMotionOutcome.Cancelled,
                applyTarget: false));

        if (!queued && RemoveActiveAnimation(element, active) is not null)
        {
            active.Completion.TrySetResult(AppMotionOutcome.Cancelled);
        }
    }

    private static void DetachCompletedHandler(ActiveAnimation active)
    {
        EventHandler<object>? completedHandler = active.CompletedHandler;
        if (completedHandler is null)
        {
            return;
        }

        active.CompletedHandler = null;
        active.Storyboard.Completed -= completedHandler;
    }

    private static TranslateTransform GetOrCreateTranslateTransform(
        FrameworkElement element)
    {
        if (MotionTransforms.TryGetValue(
                element,
                out TranslateTransform? ownedTransform))
        {
            if (ReferenceEquals(element.RenderTransform, ownedTransform))
            {
                return ownedTransform;
            }

            if (element.RenderTransform is null ||
                IsDefaultIdentityTransform(element.RenderTransform))
            {
                element.RenderTransform = ownedTransform;
                return ownedTransform;
            }

            throw new InvalidOperationException(
                "AppMotion cannot animate an element after its motion transform " +
                "has been replaced by another RenderTransform.");
        }

        if (element.RenderTransform is not null &&
            !IsDefaultIdentityTransform(element.RenderTransform))
        {
            throw new InvalidOperationException(
                "AppMotion requires a dedicated wrapper element when a " +
                "non-identity RenderTransform is already assigned.");
        }

        TranslateTransform transform = new();
        MotionTransforms.Add(element, transform);
        element.RenderTransform = transform;
        return transform;
    }

    private static bool IsDefaultIdentityTransform(Transform transform)
    {
        return transform is MatrixTransform matrixTransform &&
            matrixTransform.Matrix.IsIdentity;
    }

    private static void VerifyUiThread(FrameworkElement element)
    {
        if (!element.DispatcherQueue.HasThreadAccess)
        {
            throw new InvalidOperationException(
                "AppMotion must be invoked on the element UI thread.");
        }
    }

    private static void AddAnimation(
        Storyboard storyboard,
        DependencyObject target,
        string property,
        double from,
        double to,
        Duration duration,
        EasingFunctionBase easing)
    {
        DoubleAnimation animation = new()
        {
            From = from,
            To = to,
            Duration = duration,
            EasingFunction = easing,
            EnableDependentAnimation = false
        };

        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        storyboard.Children.Add(animation);
    }

    private sealed class ActiveAnimation
    {
        internal ActiveAnimation(
            Storyboard storyboard,
            TranslateTransform transform,
            DispatcherQueue dispatcherQueue,
            TaskCompletionSource<AppMotionOutcome> completion,
            double targetOpacity,
            double targetTranslateX,
            double targetTranslateY)
        {
            Storyboard = storyboard;
            Transform = transform;
            DispatcherQueue = dispatcherQueue;
            Completion = completion;
            TargetOpacity = targetOpacity;
            TargetTranslateX = targetTranslateX;
            TargetTranslateY = targetTranslateY;
        }

        internal Storyboard Storyboard { get; }

        internal TranslateTransform Transform { get; }

        internal DispatcherQueue DispatcherQueue { get; }

        internal TaskCompletionSource<AppMotionOutcome> Completion { get; }

        internal EventHandler<object>? CompletedHandler { get; set; }

        internal double TargetOpacity { get; }

        internal double TargetTranslateX { get; }

        internal double TargetTranslateY { get; }

        internal bool HasStarted { get; set; }

        internal bool IsTerminated { get; set; }

        internal CancellationTokenRegistration CancellationRegistration
        {
            get;
            set;
        }
    }
}
