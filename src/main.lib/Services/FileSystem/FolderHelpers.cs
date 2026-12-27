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
        public void EnsureFolderExists(string path, string label, VerificationLevel verificationLevel)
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
                    throw new Exception($"Unable to create {label} {path}", ex);
                }
            }
            else
            {
                log.Debug("Use existing {label} folder {path}", label, path);
            }
            if (verificationLevel > VerificationLevel.None)
            {
                EnsureTrusted(di, label, verificationLevel);
            }
        }

        private void EnsureTrusted(DirectoryInfo root, string label, VerificationLevel level)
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
            var children = root.GetFileSystemInfos("*", SearchOption.AllDirectories);
            if (children.Length == 0)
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
            if (trusted)
            {
                log.Debug("... owner and access control list verified.", root.FullName);
                return;
            }

            var fileMessages = new Dictionary<string, HashSet<string>>();
            var folderMessages = new Dictionary<string, HashSet<string>>();
            foreach (var child in children)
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
                log.Warning("{count} folder(s) {key} - check verbose log for overview", key.Value.Count, key.Key);
                foreach (var path in key.Value)
                {
                    log.Verbose("- {path}", path);
                }
            }
            foreach (var key in fileMessages)
            {
                log.Warning("{count} file(s) {key} - check verbose log for overview", key.Value.Count, key.Key);
                foreach (var path in key.Value)
                {
                    log.Verbose("- {path}", path);
                }
            }
            log.Warning("Please review the folder and its contents and manually address any security issues.");
            if (level == VerificationLevel.Strict && !trusted)
            {
                log.Error($"This is fatal because Security.StrictFolderAccessChecks is enabled in settings.json");
                throw new Exception("Strict folder access checks failed, review the warnings above and fix any security issues.");
            }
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
