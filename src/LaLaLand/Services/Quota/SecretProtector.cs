using System.Runtime.InteropServices;
using System.Text;

namespace LaLaLand.Services.Quota;

/// <summary>Windows data protection (DPAPI): only this Windows user on this computer can decrypt.</summary>
public static class SecretProtector
{
    private const int UiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    public static string Protect(string secret) =>
        secret.Length == 0 ? "" : Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(secret), protect: true)
            ?? throw new InvalidOperationException("Windows could not encrypt the key"));

    /// <summary>Null when it was encrypted by another user or computer, or is damaged.</summary>
    public static string? Unprotect(string value)
    {
        if (value.Length == 0)
            return "";
        try { return Transform(Convert.FromBase64String(value), protect: false) is { } bytes ? Encoding.UTF8.GetString(bytes) : null; }
        catch (FormatException) { return null; }
    }

    private static byte[]? Transform(byte[] bytes, bool protect)
    {
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        var output = default(Blob);
        try
        {
            var input = new Blob { Size = bytes.Length, Data = handle.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok)
                return null;
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            handle.Free();
            if (output.Data != IntPtr.Zero)
                LocalFree(output.Data);
        }
    }
}
