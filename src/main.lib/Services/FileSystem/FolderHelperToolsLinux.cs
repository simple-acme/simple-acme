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
        /// <summary>
        /// See who is the directory owner
        /// </summary>
        /// <param name="di"></param>
        /// <returns></returns>
        public FileSystemOwnerInfo CheckDirectoryOwner(DirectoryInfo di) => GetPathOwner(di.FullName);
        /// <summary>
        /// Retrieves ownership information for the specified file.
        /// </summary>
        /// <param name="fi">The file whose ownership information is requested.</param>
        /// <returns>The ownership information for the file.</returns>
        public FileSystemOwnerInfo CheckFileOwner(FileInfo fi) => GetPathOwner(fi.FullName);

        /// <summary>
        /// Gets ownership information for a file system path.
        /// </summary>
        /// <param name="path">The file system path whose owner is retrieved.</param>
        /// <returns>Ownership details, including whether the owner is trusted and matches the effective user.</returns>
        private static FileSystemOwnerInfo GetPathOwner(string path)
        {
            try
            {
                var owner = ReadUnixOwner(path);
                if (owner == 0)
                {
                    return new FileSystemOwnerInfo()
                    {
                        Trusted = true,
                        Current = false,
                        Name = "root"
                    };
                }
                var current = owner == GetEffectiveUserId();
                return new FileSystemOwnerInfo()
                {
                    Trusted = current,
                    Current = current,
                    Name = current ? "current user" : $"user {owner}"   
                };
            }
            catch
            {
                return new FileSystemOwnerInfo()
                {
                    Trusted = false,
                    Current = false,
                    Name = "Unknown"
                };
            }
        }

        public FileSystemAccessInfo CheckDirectoryAccess(DirectoryInfo di) => GetPathAccess(di.FullName);
        public FileSystemAccessInfo CheckFileAccess(FileInfo fi) => GetPathAccess(fi.FullName);

        /// <summary>
        /// Gets ownership information for a file system path.
        /// </summary>
        /// <param name="path">The file system path whose owner is retrieved.</param>
        /// <returns>Ownership details, including whether the owner is trusted and 
        /// matches the effective user.</returns>
        private static FileSystemAccessInfo GetPathAccess(string path)
        {
            try
            {
                var currentMode = File.GetUnixFileMode(path);
                var others = currentMode.HasFlag(UnixFileMode.OtherRead) ||
                    currentMode.HasFlag(UnixFileMode.OtherExecute) ||
                    currentMode.HasFlag(UnixFileMode.OtherWrite);
                return new FileSystemAccessInfo()
                {
                    Trusted = true, // root can always access the folder
                    OtherUsers = others ? ["Others"] : Array.Empty<string>()
                };
            }
            catch
            {
                return new FileSystemAccessInfo()
                {
                    Trusted = true,  // root can always access the folder
                    OtherUsers = ["Unknown"]
                };
            }
        }

        /// <summary>
        /// On Linux we don't have a method to chown the folder
        /// It's also not really needed because the cronjob is
        /// likely to run as the current user
        /// </summary>
        /// <param name="di"></param>
        public void FixDirectoryOwner(DirectoryInfo di) {}

        /// <summary>
        /// Make sure that the "other" set doesn't have access to the folder
        /// </summary>
        /// <param name="di"></param>
        /// <param name="legacy"></param>
        public void FixDirectoryAccess(DirectoryInfo di, bool legacy)
        {
            try
            {
                var currentMode = File.GetUnixFileMode(di.FullName);
                if (currentMode.HasFlag(UnixFileMode.OtherRead) ||
                    currentMode.HasFlag(UnixFileMode.OtherExecute) ||
                    currentMode.HasFlag(UnixFileMode.OtherWrite))
                {
                    var newMode = currentMode & ~(UnixFileMode.OtherRead | UnixFileMode.OtherExecute | UnixFileMode.OtherWrite);
                    File.SetUnixFileMode(di.FullName, newMode);
                }
            }
            catch (Exception ex)
            {
                log.Error(ex, "Error updating file mode for {folder}", di.FullName);
            }
        }
        
        /// <summary>
        /// Try to determine path owner in two different ways
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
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
            catch
            {
                return null;
            }
        }

        [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        private static unsafe partial int Statx(int dirfd, string path, int flags, uint mask, byte* buffer);

        [LibraryImport("libc", EntryPoint = "geteuid")]
        private static partial uint GetEffectiveUserId();

    }
}