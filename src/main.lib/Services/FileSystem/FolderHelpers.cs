using Org.BouncyCastle.Bcpg;
using PKISharp.WACS.Services;
using System;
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
                    log.Debug($"Created {label} folder {{path}}", path);
                }
                catch (Exception ex)
                {
                    throw new Exception($"Unable to create {label} {path}", ex);
                }
            }
            else
            {
                log.Debug($"Use existing {label} folder {{path}}", path);
            }
            if (verificationLevel > VerificationLevel.None)
            {
                EnsureTrusted(di, label, verificationLevel);
            }
        }

        private void EnsureTrusted(DirectoryInfo root, string label, VerificationLevel level)
        {
            log.Information("Security check for {label} folder {folder}...", label, root.FullName);
            var ownerInfo = tools.CheckDirectoryOwner(root);
            if (!ownerInfo.Trusted)
            {
                // Try to make the owner trusted if we can
                if (ownerInfo.Current)
                {
                    tools.FixDirectoryOwner(root);
                    ownerInfo = tools.CheckDirectoryOwner(root);
                }
            }

            var initialAccessInfo = tools.CheckDirectoryAccess(root);
            var accessInfo = initialAccessInfo;
            // In any case we will try to harden the ACL...
            tools.FixDirectoryAccess(root);
            var children = root.GetFileSystemInfos("*", SearchOption.AllDirectories);
            if (children.Length == 0)
            {
                // ... but only if there were no children yet we will let any
                // lapse in security pass without warning.
                accessInfo = tools.CheckDirectoryAccess(root);
            }

            var trustedOwner = ownerInfo.Current || ownerInfo.Trusted;
            var trustedAccess = accessInfo.OtherUsers?.Any() == false;
            var trusted = trustedOwner && trustedAccess;
            if (!trustedOwner)
            {
                log.Warning("Owned by {1}, expected current user or privileged principals.", label, root.FullName, ownerInfo.Name);
            }
            if (!trustedAccess)
            {
                log.Warning("Can be accessed by {1}, expected only current user or privileged principals.", label, root.FullName, string.Join(", ", accessInfo.OtherUsers ?? []));
            }
            if (!trusted)
            {
                log.Warning("Please review the folder and its contents and manually address any security issues.");
            }
            else
            {
                log.Information("... owner and access control list verified.", root.FullName);
                return;
            }
            foreach (var child in children)
            {
                if (child is DirectoryInfo di)
                {
                    ownerInfo = tools.CheckDirectoryOwner(di);
                    accessInfo = tools.CheckDirectoryAccess(di);
                    trustedAccess = accessInfo.OtherUsers?.Any() == false;
                    if (!ownerInfo.Trusted && !ownerInfo.Current)
                    {
                        log.Warning("- Folder {1} is owned by {2}",  di.FullName[root.FullName.Length..], ownerInfo.Name);
                    }
                    if (!trustedAccess)
                    {
                        log.Warning("- Folder {1} can be accessed by {2}", di.FullName[root.FullName.Length..], string.Join(", ", accessInfo.OtherUsers ?? []));
                    }
                }
                else if (child is FileInfo fi)
                {
                    ownerInfo = tools.CheckFileOwner(fi);
                    accessInfo = tools.CheckFileAccess(fi);
                    trustedAccess = accessInfo.OtherUsers?.Any() == false;
                    if (!ownerInfo.Trusted && !ownerInfo.Current)
                    {
                        log.Warning("- File {1} is owned by {2}", fi.FullName[root.FullName.Length..], ownerInfo.Name);
                    }
                    if (!trustedAccess)
                    {
                        log.Warning("- File {1} can be accessed by {2}", fi.FullName[root.FullName.Length..], string.Join(", ", accessInfo.OtherUsers ?? []));
                    }
                }
            }
            if (level == VerificationLevel.Strict && !trusted)
            {
                log.Error($"This is fatal because Security.StrictFolderAccessChecks is enabled in settings.json");
                throw new Exception("Strict folder access checks failed, review the warnings above and fix any security issues.");
            }
        }
    }
}
