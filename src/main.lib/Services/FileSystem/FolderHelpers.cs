using PKISharp.WACS.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PKISharp.WACS.Configuration.Settings
{
    public class FolderHelpers(ILogService log, IFolderHelperTools tools)
    {
        public enum VerificationLevel
        {
            None = 0,
            Basic = 1,
            Strict = 2
        }

        /// <summary>
        /// Create folder if needed
        /// </summary>
        /// <param name="path"></param>
        /// <param name="label"></param>
        /// <exception cref="Exception"></exception>
        public bool EnsureFolder(string path, string label, VerificationLevel verificationLevel)
        {
            var di = new DirectoryInfo(path);
            if (!di.Exists)
            {
                try
                {
                    di = Directory.CreateDirectory(path);
                    log.Debug("Created {label} folder {path}", label, path);
                }
                catch (Exception ex)
                {
                    log.Error(ex, "Error creating {label} folder {path}", label, path);
                    return false;
                }
            }
            else
            {
                log.Debug("Use existing {label} folder {path}", label, path);
            }
            if (verificationLevel > VerificationLevel.None)
            {
                return EnsureTrusted(di, label, verificationLevel);
            }
            return true;
        }

        /// <summary>
        /// Test if a folder is the same as, or located (at any level) inside of another 
        /// folder. Used to decide which folders need to be verified, so when there is any
        /// doubt about the location, the answer is no.
        /// </summary>
        /// <param name="path"></param>
        /// <param name="parent"></param>
        /// <returns></returns>
        internal static bool IsInside(string path, string parent)
        {
            var mode = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            try
            {
                var realPath = RealPath(path);
                var realParent = RealPath(parent);
                // Separator makes sure that C:\Test2 is not considered to be inside of C:\Test
                var prefix = Path.EndsInDirectorySeparator(realParent) ? realParent : realParent + Path.DirectorySeparatorChar;
                return realPath.Equals(realParent, mode) || realPath.StartsWith(prefix, mode);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Get the absolute path of a folder, following symbolic links and junctions
        /// at every level. The folder itself doesn't have to exist (yet).
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
        /// <exception cref="IOException"></exception>
        private static string RealPath(string path)
        {
            const int maxLinks = 40;
            var ret = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            for (var i = 0; i < maxLinks; i++)
            {
                // Find the link closest to the root
                var link = default(DirectoryInfo);
                for (var folder = new DirectoryInfo(ret); folder != null; folder = folder.Parent)
                {
                    if (folder.LinkTarget != null)
                    {
                        link = folder;
                    }
                }
                if (link == null)
                {
                    return ret;
                }
                // Replace it with the target, which may contain other links
                var target = link.ResolveLinkTarget(false)!.FullName;
                ret = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(target, Path.GetRelativePath(link.FullName, ret))));
            }
            throw new IOException($"Too many links in {path}");
        }

        private bool EnsureTrusted(DirectoryInfo root, string label, VerificationLevel level)
        {
            log.Debug("Security check for {label} folder {folder}...", label, root.FullName);
            var ownerInfo = tools.CheckDirectoryOwner(root);
            if (!ownerInfo.Trusted)
            {
                // Try to make the owner trusted if we can,
                // so that the scheduled task will also trust it
                if (ownerInfo.Current)
                {
                    tools.FixDirectoryOwner(root);
                    ownerInfo = tools.CheckDirectoryOwner(root);
                }
            }

            var accessInfo = tools.CheckDirectoryAccess(root);
            if (IsEmpty(root))
            {
                // Harden the ACL completely if the folder is empty,
                // because we know that no other users should have
                // access to it.
                tools.FixDirectoryAccess(root, false);
                accessInfo = tools.CheckDirectoryAccess(root);
            }
            var trustedOwner = ownerInfo.Current || ownerInfo.Trusted;
            var trustedAccess = accessInfo.OtherUsers?.Any() == false;
            var trusted = trustedOwner && trustedAccess;
            if (!trusted)
            {
                log.Warning("Security review of {label} folder {path} raised issue(s).", label, root.FullName);
            }
            if (!trustedOwner)
            {
                log.Warning("- Is owned by {owner} which is not a trusted principal.", ownerInfo.Name);
            }
            if (!trustedAccess)
            {
                log.Warning("- Can be accessed by {users} which is not a trusted principal.", string.Join(", ", accessInfo.OtherUsers ?? []));
                if (level == VerificationLevel.Basic)
                {
                    // In basic mode still remove access for other users,
                    // because that was the default behavior in previous
                    // versions of simple-acme. In strict mode we cannot
                    // do that quietly anymore because we have to warn and
                    // enforce the user to review it manually. 
                    tools.FixDirectoryAccess(root, true);
                    accessInfo = tools.CheckDirectoryAccess(root);
                    trustedAccess = accessInfo.OtherUsers?.Any() == false;
                    if (trustedAccess)
                    {
                        log.Warning("This was fixed automatically. This warning will not show on subsequent runs.");
                    }
                }
            }


            var fileMessages = new Dictionary<string, HashSet<string>>();
            var folderMessages = new Dictionary<string, HashSet<string>>();
            foreach (var child in GetContents(root))
            {
                if (child is DirectoryInfo di)
                {
                    ownerInfo = tools.CheckDirectoryOwner(di);
                    accessInfo = tools.CheckDirectoryAccess(di);
                    trustedAccess = accessInfo.OtherUsers?.Any() == false;
                    if (!ownerInfo.Trusted && !ownerInfo.Current)
                    {
                        AddToInventory(folderMessages, $"owned by {ownerInfo.Name}", di.FullName[root.FullName.Length..]);
                    }
                    if (!trustedAccess)
                    {
                        AddToInventory(folderMessages, $"accessible to {string.Join(", ", accessInfo.OtherUsers ?? [])}", di.FullName[root.FullName.Length..]);
                    }
                }
                else if (child is FileInfo fi)
                {
                    ownerInfo = tools.CheckFileOwner(fi);
                    accessInfo = tools.CheckFileAccess(fi);
                    trustedAccess = accessInfo.OtherUsers?.Any() == false;
                    if (!ownerInfo.Trusted && !ownerInfo.Current)
                    {
                        AddToInventory(fileMessages, $"owned by {ownerInfo.Name}", fi.FullName[root.FullName.Length..]);
                    }
                    if (!trustedAccess)
                    {
                        AddToInventory(fileMessages, $"accessible to {string.Join(", ", accessInfo.OtherUsers ?? [])}", fi.FullName[root.FullName.Length..]);
                    }
                }
            }
            foreach (var key in folderMessages)
            {
                log.Warning("{count} folder(s) {key}", key.Value.Count, key.Key);
                foreach (var path in key.Value)
                {
                    log.Verbose("- {path}", path);
                }
            }
            foreach (var key in fileMessages)
            {
                log.Warning("{count} file(s) {key}", key.Value.Count, key.Key);
                foreach (var path in key.Value)
                {
                    log.Verbose("- {path}", path);
                }
            }
            
            if (trusted)
            {
                if (fileMessages.Count == 0 && folderMessages.Count == 0)
                {
                    log.Debug("... owner and access control list of {folder} verified.", root.FullName);
                    return true;
                }
                else
                {
                    log.Warning("- One or more children are owned by or accessible to untrusted users.", ownerInfo.Name);
                }
            }
            log.Warning("Please review the folder and its contents and manually address any security issues.");
            log.Warning("The log file or --verbose output will show details to investigate.");
            if (level == VerificationLevel.Strict)
            {
                log.Error($"This is fatal because Security.StrictFolderAccessChecks is enabled in settings.json");
                return false;
            }
            return true;
        }

        /// <summary>
        /// Folders that we cannot look into are not considered to be empty
        /// </summary>
        /// <param name="folder"></param>
        /// <returns></returns>
        private static bool IsEmpty(DirectoryInfo folder)
        {
            try
            {
                return !folder.EnumerateFileSystemInfos().Any();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Get all files and folders contained in the root. A single folder that is
        /// not accessible should not prevent the rest from being reviewed.
        /// </summary>
        /// <param name="root"></param>
        /// <returns></returns>
        private List<FileSystemInfo> GetContents(DirectoryInfo root)
        {
            var ret = new List<FileSystemInfo>();
            var pending = new Stack<DirectoryInfo>([root]);
            while (pending.TryPop(out var folder))
            {
                try
                {
                    foreach (var child in folder.GetFileSystemInfos())
                    {
                        ret.Add(child);
                        // Do not follow links, because they may be circular
                        if (child is DirectoryInfo di && di.LinkTarget == null)
                        {
                            pending.Push(di);
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.Warning("Unable to review contents of {folder}: {message}", folder.FullName, ex.Message);
                }
            }
            return ret;
        }

        private static void AddToInventory(Dictionary<string, HashSet<string>> inventory, string key, string path)
        {
            if (!inventory.TryGetValue(key, out var value1))
            {
                value1 = [];
                inventory.Add(key, value1);
            }
            value1.Add(path);
        }
    }
}
