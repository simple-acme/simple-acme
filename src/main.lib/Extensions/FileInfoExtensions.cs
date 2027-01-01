using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace PKISharp.WACS.Extensions
{
    public static class FileInfoExtensions
    {  
        /// <summary>
        /// Save content to a file that should not be accessible to everyone. On Unix
        /// new files get no permissions for others, where the OS might further restrict
        /// it based on the umask. Existing files are overwritten in place and therefore
        /// keep their current permissions and ownership.
        /// </summary>
        /// <param name="file"></param>
        /// <param name="content"></param>
        /// <returns></returns>
        public static async Task PrivateSave(this FileInfo file, Stream content)
        {
            var options = new FileStreamOptions()
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode =
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
            }
            using var fileStream = file.Open(options);
            await content.CopyToAsync(fileStream);
            await fileStream.FlushAsync();
        }

        public static async Task SafeWrite(string path, string? content)
        {
            var newFile = new FileInfo(path);
            await newFile.SafeWrite(content);
        }

        /// <summary>
        /// Safely write a file to disk, keeping a backup until the new content has
        /// been verified. Only meant for files in the program's own folders, because
        /// it temporarily creates additional files and replaces the original.
        /// </summary>
        /// <param name="file"></param>
        /// <param name="content"></param>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        public static async Task SafeWrite(this FileInfo file, string? content)
        {
            var newFile = new FileInfo(file.FullName + ".new");
            var previousFile = new FileInfo(file.FullName + ".previous");
            // Detect previously failed writes and abort on incomplete transaction
            if (previousFile.Exists || newFile.Exists)
            {
                throw new InvalidOperationException($"Write to {file.FullName} aborted because an earlier failure. Please check the file integrity and delete .new and/or .previous version to continue.");
            }

            string? verify;
            file.Refresh();
            var stream = new MemoryStream(Encoding.UTF8.GetBytes(content ?? ""));
            if (file.Exists)
            {
                await newFile.PrivateSave(stream);
                verify = await File.ReadAllTextAsync(newFile.FullName);
                if (verify != content)
                {
                    throw new InvalidOperationException($"Write to {file.FullName} failed. Please check file integrity and delete the .new version to continue.");
                }
                File.Replace(newFile.FullName, file.FullName, previousFile.FullName, true);
            }
            else
            {
                await file.PrivateSave(stream);
            }

            // Verify if written content can be read back
            verify = await File.ReadAllTextAsync(file.FullName);
            if (verify == content)
            {
                // Delete backup
                File.Delete(file.FullName + ".previous");
                return;
            }

            // Verification failed
            if (file.Exists)
            {
                throw new InvalidOperationException($"Overwrite of {file.FullName} failed. A backup should be available in .previous version.");
            }
            else
            {
                throw new InvalidOperationException($"Write to {file.FullName} failed");
            }
        }
    }
}
