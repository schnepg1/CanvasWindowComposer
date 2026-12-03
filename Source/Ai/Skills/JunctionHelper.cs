using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CanvasDesktop.Agent;

/// <summary>
/// Creates and safely removes Windows NTFS directory junctions (mount point reparse points)
/// without requiring administrator privileges or traversing junction targets on cleanup.
/// </summary>
internal static partial class JunctionHelper
{
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const string NonNtfsPrefix = @"\??\";

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        int nInBufferSize,
        IntPtr lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    public static bool IsJunction(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return false;
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    public static bool TryCreateJunction(string linkPath, string targetPath, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(linkPath) || string.IsNullOrWhiteSpace(targetPath))
        {
            error = "Junction link or target path is empty.";
            return false;
        }

        string fullTarget = Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (fullTarget.Length == 2 && fullTarget[1] == ':')
            fullTarget += Path.DirectorySeparatorChar;

        if (!Directory.Exists(fullTarget))
        {
            error = $"Junction target directory does not exist: {fullTarget}";
            return false;
        }

        string fullLink = Path.GetFullPath(linkPath);
        if (Directory.Exists(fullLink) || File.Exists(fullLink))
        {
            error = $"Junction link path already exists: {fullLink}";
            return false;
        }

        bool createdDirectory = false;
        try
        {
            Directory.CreateDirectory(fullLink);
            createdDirectory = true;

            using var handle = CreateFileW(
                fullLink,
                GenericWrite,
                FileShareAll,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                int win32 = Marshal.GetLastWin32Error();
                error = new Win32Exception(win32).Message;
                CleanupFailedDirectory(fullLink, createdDirectory);
                return false;
            }

            byte[] buffer = BuildMountPointBuffer(fullTarget);
            if (!DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                int win32 = Marshal.GetLastWin32Error();
                error = new Win32Exception(win32).Message;
                handle.Dispose();
                CleanupFailedDirectory(fullLink, createdDirectory);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            error = ex.Message;
            CleanupFailedDirectory(fullLink, createdDirectory);
            return false;
        }
    }

    /// <summary>
    /// Recursively deletes a directory tree while unlinking reparse points (junctions)
    /// without ever recursing into or modifying junction target directories.
    /// </summary>
    public static void DeleteDirectorySafely(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            return;

        if ((File.GetAttributes(rootPath) & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(rootPath, recursive: false);
            return;
        }

        foreach (string subDir in Directory.GetDirectories(rootPath))
        {
            DeleteDirectorySafely(subDir);
        }

        foreach (string file in Directory.GetFiles(rootPath))
        {
            var attrs = File.GetAttributes(file);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }

        Directory.Delete(rootPath, recursive: false);
    }

    private static void CleanupFailedDirectory(string path, bool createdDirectory)
    {
        if (!createdDirectory)
            return;
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static byte[] BuildMountPointBuffer(string fullTargetPath)
    {
        string substituteName = NonNtfsPrefix + fullTargetPath;
        byte[] substituteBytes = Encoding.Unicode.GetBytes(substituteName);
        byte[] printBytes = Encoding.Unicode.GetBytes(fullTargetPath);

        ushort substituteLength = checked((ushort)substituteBytes.Length);
        ushort printLength = checked((ushort)printBytes.Length);
        ushort printOffset = checked((ushort)(substituteLength + 2));
        ushort reparseDataLength = checked((ushort)(8 + substituteLength + 2 + printLength + 2));

        byte[] buffer = new byte[8 + reparseDataLength];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), IoReparseTagMountPoint);
        BitConverter.TryWriteBytes(buffer.AsSpan(4, 2), reparseDataLength);
        // bytes 6..8: Reserved = 0
        // bytes 8..10: SubstituteNameOffset = 0
        BitConverter.TryWriteBytes(buffer.AsSpan(10, 2), substituteLength);
        BitConverter.TryWriteBytes(buffer.AsSpan(12, 2), printOffset);
        BitConverter.TryWriteBytes(buffer.AsSpan(14, 2), printLength);

        substituteBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + printOffset);
        return buffer;
    }
}
