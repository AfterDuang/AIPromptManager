using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AIPromptManager.Providers.Storage;

internal static class Win32Dpapi
{
    private const uint CryptProtectUiForbidden = 0x1;

    public static byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        return Transform(
            plaintext,
            static (ref DataBlob input, out DataBlob output, out IntPtr description) =>
            {
                description = IntPtr.Zero;
                return CryptProtectData(
                    ref input,
                    "AIPromptManager provider settings",
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out output);
            },
            clearNativeOutput: false,
            operationName: "protect");
    }

    public static byte[] Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);

        return Transform(
            ciphertext,
            static (ref DataBlob input, out DataBlob output, out IntPtr description) =>
                CryptUnprotectData(
                    ref input,
                    out description,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out output),
            clearNativeOutput: true,
            operationName: "unprotect");
    }

    private static byte[] Transform(
        byte[] inputBytes,
        DataProtectionOperation operation,
        bool clearNativeOutput,
        string operationName)
    {
        GCHandle inputHandle = default;
        DataBlob output = default;
        IntPtr description = IntPtr.Zero;

        try
        {
            DataBlob input = default;

            if (inputBytes.Length > 0)
            {
                inputHandle = GCHandle.Alloc(inputBytes, GCHandleType.Pinned);
                input = new DataBlob
                {
                    Size = inputBytes.Length,
                    Data = inputHandle.AddrOfPinnedObject()
                };
            }

            if (!operation(ref input, out output, out description))
            {
                throw new DpapiOperationException(
                    operationName,
                    Marshal.GetLastWin32Error());
            }

            if (output.Size < 0 || (output.Size > 0 && output.Data == IntPtr.Zero))
            {
                throw new DpapiOperationException(operationName, errorCode: 0);
            }

            byte[] result = new byte[output.Size];

            if (output.Size > 0)
            {
                Marshal.Copy(output.Data, result, 0, output.Size);
            }

            return result;
        }
        finally
        {
            if (clearNativeOutput && output.Data != IntPtr.Zero && output.Size > 0)
            {
                byte[] zeros = new byte[output.Size];
                Marshal.Copy(zeros, 0, output.Data, output.Size);
            }

            if (output.Data != IntPtr.Zero)
            {
                _ = LocalFree(output.Data);
            }

            if (description != IntPtr.Zero)
            {
                _ = LocalFree(description);
            }

            if (inputHandle.IsAllocated)
            {
                inputHandle.Free();
            }
        }
    }

    private delegate bool DataProtectionOperation(
        ref DataBlob input,
        out DataBlob output,
        out IntPtr description);

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;

        public IntPtr Data;
    }

    [DllImport("Crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        uint flags,
        out DataBlob dataOut);

    [DllImport("Crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        out IntPtr dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        uint flags,
        out DataBlob dataOut);

    [DllImport("Kernel32.dll", SetLastError = false)]
    private static extern IntPtr LocalFree(IntPtr memory);
}

internal sealed class DpapiOperationException : Win32Exception
{
    public DpapiOperationException(string operationName, int errorCode)
        : base(errorCode, $"Windows DPAPI {operationName} operation failed.")
    {
    }
}
