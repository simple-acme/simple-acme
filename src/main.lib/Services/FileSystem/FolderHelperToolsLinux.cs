using PKISharp.WACS.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PKISharp.WACS.Configuration.Settings
{
    [SupportedOSPlatform("linux")]
    internal partial class FolderHelperToolsLinux(ILogService log) : IFolderHelperTools
    {
        private const int AT_FDCWD = -100;
        private const int AT_SYMLINK_NOFOLLOW = 0x100;
        private const uint STATX_UID = 0x8;
        private const int StatxBufferSize = 256;
        private const int StatxUidOffset = 20;
        private const int ENOENT = 2;
        private const int EACCES = 13;
        private const int ENOTDIR = 20;
        private const int ENAMETOOLONG = 36;
        private const int ELOOP = 40;

        public void EnsureAcl(DirectoryInfo di, string label, bool created)
        {
            var currentMode = File.GetUnixFileMode(di.FullName);
            if (currentMode.HasFlag(UnixFileMode.OtherRead) ||
                currentMode.HasFlag(UnixFileMode.OtherExecute) ||
                currentMode.HasFlag(UnixFileMode.OtherWrite))
            {
                if (!created)
                {
                    log.Warning("All users currently have access to {path}.", di.FullName);
                    log.Warning("We will now try to limit access to improve security...", label, di.FullName);
                }
                var newMode = currentMode & ~(UnixFileMode.OtherRead | UnixFileMode.OtherExecute | UnixFileMode.OtherWrite);
                log.Warning("Change file mode in {label} to {newMode}", label, newMode);
                File.SetUnixFileMode(di.FullName, newMode);
            }
        }

        public bool EnsureOwner(DirectoryInfo di)
        {
            var owner = ReadUnixOwner(di.FullName);
            if (owner == null)
            {
                return false;
            }
            else if (owner == 0)
            {
                return true;
            }
            else
            {
                return owner == GetEffectiveUserId();
            }
        }

        private static uint? ReadUnixOwner(string path)
        {
            try
            {
                return StatxOwner(path);
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                return StatOwner(path);
            }
        }

        private static unsafe uint? StatxOwner(string path)
        {
            var buffer = stackalloc byte[StatxBufferSize];
            new Span<byte>(buffer, StatxBufferSize).Clear();
            if (Statx(AT_FDCWD, path, AT_SYMLINK_NOFOLLOW, STATX_UID, buffer) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error is ENOENT or ENOTDIR or EACCES or ENAMETOOLONG or ELOOP)
                {
                    return null;
                }
                // Kernels or sandboxes without statx support
                return StatOwner(path);
            }
            var mask = *(uint*)buffer;
            if ((mask & STATX_UID) == 0)
            {
                return null;
            }
            return *(uint*)(buffer + StatxUidOffset);
        }

        private static uint? StatOwner(string path)
        {
            var options = new ProcessStartInfo("/usr/bin/stat")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            options.ArgumentList.Add("-c");
            options.ArgumentList.Add("%u");
            options.ArgumentList.Add("--");
            options.ArgumentList.Add(path);
            try
            {
                using var process = Process.Start(options);
                if (process == null)
                {
                    return null;
                }
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(60000))
                {
                    process.Kill();
                    return null;
                }
                output.Wait();
                error.Wait();
                return process.ExitCode == 0 && uint.TryParse(output.Result.Trim(), out var uid) ? uid : null;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            {
                return null;
            }
        }

        [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        private static unsafe partial int Statx(int dirfd, string path, int flags, uint mask, byte* buffer);

        [LibraryImport("libc", EntryPoint = "geteuid")]
        private static partial uint GetEffectiveUserId();
        public FileSystemOwnerInfo CheckDirectoryOwner(DirectoryInfo di) => throw new NotImplementedException();
        public FileSystemOwnerInfo CheckFileOwner(FileInfo fi) => throw new NotImplementedException();
        public FileSystemAccessInfo CheckDirectoryAccess(DirectoryInfo di) => throw new NotImplementedException();
        public FileSystemAccessInfo CheckFileAccess(FileInfo fi) => throw new NotImplementedException();
        public void FixDirectoryOwner(DirectoryInfo di) => throw new NotImplementedException();
        public void FixDirectoryAccess(DirectoryInfo di, bool legacy) => throw new NotImplementedException();
    }
}