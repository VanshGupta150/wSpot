using System;
using System.Runtime.InteropServices;
using System.Text;

namespace wSpot.Services
{
    /// <summary>
    /// Encrypts sensitive settings (like API keys) at rest using Windows DPAPI
    /// (CurrentUser scope) via crypt32.dll with zero extra package dependencies.
    /// </summary>
    public static class SecretProtector
    {
        public const string Prefix = "dpapi:";
        private const int CryptProtectUiForbidden = 0x01;

        public static bool IsProtected(string? value) =>
            !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

        public static string Protect(string plaintext)
        {
            if (string.IsNullOrEmpty(plaintext))
                return string.Empty;

            if (IsProtected(plaintext))
                return plaintext;

            byte[] inputBytes = Encoding.UTF8.GetBytes(plaintext);
            DATA_BLOB inputBlob = default;
            DATA_BLOB outputBlob = default;

            try
            {
                inputBlob = CreateBlob(inputBytes);
                if (!CryptProtectData(ref inputBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outputBlob))
                    throw new InvalidOperationException($"DPAPI CryptProtectData failed (error {Marshal.GetLastWin32Error()}).");

                byte[] protectedBytes = new byte[outputBlob.cbData];
                Marshal.Copy(outputBlob.pbData, protectedBytes, 0, outputBlob.cbData);
                return Prefix + Convert.ToBase64String(protectedBytes);
            }
            finally
            {
                FreeBlob(ref inputBlob, allocatedByUs: true);
                FreeBlob(ref outputBlob, allocatedByUs: false);
            }
        }

        public static string? Unprotect(string? stored)
        {
            if (string.IsNullOrEmpty(stored))
                return stored;

            if (!IsProtected(stored))
                return stored;

            byte[] protectedBytes;
            try
            {
                protectedBytes = Convert.FromBase64String(stored.Substring(Prefix.Length));
            }
            catch
            {
                return null;
            }

            DATA_BLOB inputBlob = default;
            DATA_BLOB outputBlob = default;

            try
            {
                inputBlob = CreateBlob(protectedBytes);
                if (!CryptUnprotectData(ref inputBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outputBlob))
                    return null;

                byte[] plaintextBytes = new byte[outputBlob.cbData];
                Marshal.Copy(outputBlob.pbData, plaintextBytes, 0, outputBlob.cbData);
                return Encoding.UTF8.GetString(plaintextBytes);
            }
            finally
            {
                FreeBlob(ref inputBlob, allocatedByUs: true);
                FreeBlob(ref outputBlob, allocatedByUs: false);
            }
        }

        private static DATA_BLOB CreateBlob(byte[] bytes)
        {
            IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return new DATA_BLOB { cbData = bytes.Length, pbData = ptr };
        }

        private static void FreeBlob(ref DATA_BLOB blob, bool allocatedByUs)
        {
            if (blob.pbData == IntPtr.Zero) return;
            if (allocatedByUs)
                Marshal.FreeHGlobal(blob.pbData);
            else
                LocalFree(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DATA_BLOB pDataIn,
            string? szDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DATA_BLOB pDataIn,
            IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DATA_BLOB pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);
    }
}
