using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AIPromptManager.Workspaces;

internal static class SegmentPartitioner
{
    internal static IReadOnlyList<SegmentDraftDto> Partition(
        Guid projectId,
        IReadOnlyList<ShotDraftDto> shots,
        IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
        int maxDurationSeconds)
    {
        ArgumentNullException.ThrowIfNull(shots);
        ArgumentNullException.ThrowIfNull(referenceAssets);

        if (projectId == Guid.Empty ||
            maxDurationSeconds is < VideoGenerationRules.MinDurationSeconds or
                > VideoGenerationRules.MaxDurationSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDurationSeconds));
        }

        List<AtomicUnit> units = CreateAtomicUnits(
            shots,
            maxDurationSeconds);

        if (units.Count == 0)
        {
            return Array.Empty<SegmentDraftDto>();
        }

        int segmentCount = DetermineMinimumSegmentCount(
            units,
            maxDurationSeconds);
        PartitionCandidate best = FindBestPartition(
            units,
            maxDurationSeconds,
            segmentCount);
        SegmentDraftDto[] segments = new SegmentDraftDto[segmentCount];
        int startUnit = 0;

        for (int index = 0; index < best.EndUnitIndexes.Length; index++)
        {
            int endUnit = best.EndUnitIndexes[index];
            SegmentShotSliceDto[] slices = units
                .Skip(startUnit)
                .Take(endUnit - startUnit)
                .Select(unit => unit.Slice)
                .ToArray();
            decimal startSeconds = slices[0].StartSeconds;
            decimal endSeconds = slices[^1].EndSeconds;
            Guid[] referenceAssetIds = ResolveReferenceAssetIds(
                slices,
                referenceAssets);
            int sequence = index + 1;
            IReadOnlyList<SegmentShotSliceDto> readOnlySlices =
                Array.AsReadOnly(slices);

            segments[index] = new SegmentDraftDto(
                CreateDeterministicSegmentId(
                    projectId,
                    sequence,
                    slices),
                sequence,
                startSeconds,
                endSeconds,
                string.Empty,
                readOnlySlices,
                string.Empty,
                Array.AsReadOnly(referenceAssetIds))
            {
                VisualDescription = CreateVisualDescription(
                    readOnlySlices,
                    shots)
            };
            startUnit = endUnit;
        }

        return Array.AsReadOnly(segments);
    }

    internal static string CreateVisualDescription(
        IReadOnlyList<SegmentShotSliceDto> slices,
        IReadOnlyList<ShotDraftDto> shots)
    {
        ArgumentNullException.ThrowIfNull(slices);
        ArgumentNullException.ThrowIfNull(shots);

        Dictionary<int, ShotDraftDto> shotsBySequence = [];

        foreach (ShotDraftDto shot in shots)
        {
            if (!shotsBySequence.TryAdd(shot.Sequence, shot))
            {
                throw new InvalidOperationException(
                    "Shot sequences must be unique.");
            }
        }

        StringBuilder description = new();

        foreach (SegmentShotSliceDto slice in slices)
        {
            if (!shotsBySequence.TryGetValue(
                    slice.ShotSequence,
                    out ShotDraftDto? shot))
            {
                throw new InvalidOperationException(
                    "Segment slices must reference existing shots.");
            }

            if (description.Length > 0)
            {
                description.AppendLine();
            }

            description.Append('【');
            description.Append(FormatSeconds(slice.StartSeconds));
            description.Append('–');
            description.Append(FormatSeconds(slice.EndSeconds));
            description.Append("秒】画面：");
            description.Append(shot.Description);
        }

        return description.ToString();
    }

    private static string FormatSeconds(decimal value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static List<AtomicUnit> CreateAtomicUnits(
        IReadOnlyList<ShotDraftDto> shots,
        int maxDurationSeconds)
    {
        List<AtomicUnit> units = [];
        decimal maxDuration = maxDurationSeconds;

        foreach (ShotDraftDto shot in shots)
        {
            if (!ProjectWorkspaceValidation.TryParseShotTimeRange(
                    shot.TimeRange,
                    out decimal shotStart,
                    out decimal shotEnd) ||
                shotEnd <= shotStart)
            {
                throw new ArgumentException(
                    "Shots must contain valid time ranges.",
                    nameof(shots));
            }

            decimal cursor = shotStart;

            while (shotEnd - cursor > maxDuration)
            {
                decimal sliceEnd = cursor + maxDuration;
                units.Add(new AtomicUnit(
                    new SegmentShotSliceDto(
                        shot.Sequence,
                        cursor,
                        sliceEnd)));
                cursor = sliceEnd;
            }

            if (cursor < shotEnd)
            {
                units.Add(new AtomicUnit(
                    new SegmentShotSliceDto(
                        shot.Sequence,
                        cursor,
                        shotEnd)));
            }
        }

        return units;
    }

    private static int DetermineMinimumSegmentCount(
        IReadOnlyList<AtomicUnit> units,
        decimal maxDuration)
    {
        int count = 1;
        decimal currentDuration = 0;

        foreach (AtomicUnit unit in units)
        {
            if (currentDuration > 0 &&
                currentDuration + unit.DurationSeconds > maxDuration)
            {
                count++;
                currentDuration = 0;
            }

            currentDuration += unit.DurationSeconds;
        }

        return count;
    }

    private static PartitionCandidate FindBestPartition(
        IReadOnlyList<AtomicUnit> units,
        decimal maxDuration,
        int segmentCount)
    {
        int unitCount = units.Count;
        decimal[] prefixDurations = new decimal[unitCount + 1];

        for (int index = 0; index < unitCount; index++)
        {
            prefixDurations[index + 1] =
                prefixDurations[index] + units[index].DurationSeconds;
        }

        PartitionCandidate?[,] best =
            new PartitionCandidate?[segmentCount + 1, unitCount + 1];
        best[0, 0] = new PartitionCandidate(
            0,
            Array.Empty<decimal>(),
            Array.Empty<int>());

        for (int usedSegments = 1;
            usedSegments <= segmentCount;
            usedSegments++)
        {
            for (int endUnit = usedSegments;
                endUnit <= unitCount;
                endUnit++)
            {
                for (int startUnit = endUnit - 1;
                    startUnit >= usedSegments - 1;
                    startUnit--)
                {
                    decimal duration = prefixDurations[endUnit] -
                        prefixDurations[startUnit];

                    if (duration > maxDuration)
                    {
                        break;
                    }

                    PartitionCandidate? previous =
                        best[usedSegments - 1, startUnit];

                    if (previous is null)
                    {
                        continue;
                    }

                    decimal[] durations =
                        new decimal[usedSegments];
                    int[] endIndexes = new int[usedSegments];
                    Array.Copy(
                        previous.Durations,
                        durations,
                        previous.Durations.Length);
                    Array.Copy(
                        previous.EndUnitIndexes,
                        endIndexes,
                        previous.EndUnitIndexes.Length);
                    durations[^1] = duration;
                    endIndexes[^1] = endUnit;
                    PartitionCandidate candidate = new(
                        previous.SumSquaredDurations + duration * duration,
                        durations,
                        endIndexes);
                    PartitionCandidate? current =
                        best[usedSegments, endUnit];

                    if (current is null || IsBetter(candidate, current))
                    {
                        best[usedSegments, endUnit] = candidate;
                    }
                }
            }
        }

        return best[segmentCount, unitCount] ??
            throw new InvalidOperationException(
                "No valid segment partition could be produced.");
    }

    private static bool IsBetter(
        PartitionCandidate candidate,
        PartitionCandidate current)
    {
        if (candidate.SumSquaredDurations != current.SumSquaredDurations)
        {
            return candidate.SumSquaredDurations <
                current.SumSquaredDurations;
        }

        for (int index = 0; index < candidate.Durations.Length; index++)
        {
            if (candidate.Durations[index] != current.Durations[index])
            {
                return candidate.Durations[index] >
                    current.Durations[index];
            }
        }

        return false;
    }

    private static Guid[] ResolveReferenceAssetIds(
        IReadOnlyList<SegmentShotSliceDto> slices,
        IReadOnlyList<ReferenceAssetPromptDto> referenceAssets)
    {
        HashSet<int> shotSequences = slices
            .Select(value => value.ShotSequence)
            .ToHashSet();

        return referenceAssets
            .Where(asset => asset.SourceShotSequences.Any(
                shotSequences.Contains))
            .Select(asset => asset.Id)
            .ToArray();
    }

    private static Guid CreateDeterministicSegmentId(
        Guid projectId,
        int sequence,
        IReadOnlyList<SegmentShotSliceDto> slices)
    {
        StringBuilder identity = new();
        identity.Append(projectId.ToString("N", CultureInfo.InvariantCulture));
        identity.Append('|').Append(sequence);

        foreach (SegmentShotSliceDto slice in slices)
        {
            identity.Append('|').Append(slice.ShotSequence);
            identity.Append(':').Append(slice.StartSeconds.ToString(
                CultureInfo.InvariantCulture));
            identity.Append(':').Append(slice.EndSeconds.ToString(
                CultureInfo.InvariantCulture));
        }

        byte[] hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(identity.ToString()));
        return new Guid(hash.AsSpan(0, 16));
    }

    private sealed record AtomicUnit(SegmentShotSliceDto Slice)
    {
        public decimal DurationSeconds =>
            Slice.EndSeconds - Slice.StartSeconds;
    }

    private sealed record PartitionCandidate(
        decimal SumSquaredDurations,
        decimal[] Durations,
        int[] EndUnitIndexes);
}
