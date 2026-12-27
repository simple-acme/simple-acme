using PKISharp.WACS.Services;
using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PKISharp.WACS.Configuration.Settings.FileSystem
{
    [SupportedOSPlatform("windows")]
    internal class FolderHelperToolsWindows(ILogService logger, AdminService admin) : IFolderHelperTools
    {
        /// <summary>
        /// Ensure proper owner for a folder. This is important because the owner of a folder can change 
        /// the ACL and grant access to other users. If a folder is not owned by a trusted user (yet) 
        /// then all files contained inside should be considered suspect.
        /// </summary>
        public FileSystemOwnerInfo CheckDirectoryOwner(DirectoryInfo di)
        {
            try
            {
                var acl = di.GetAccessControl(AccessControlSections.Owner);
                return CheckOwner(acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier);
            }
            catch
            {
                return new FileSystemOwnerInfo() { Name = "Unknown" };
            }
        }

        /// <summary>
        /// Ensure proper owner for a file. This is important because the owner of a file can change 
        /// the ACL and grant access to other users. If a file is not owned by a trusted user (yet) 
        /// then it should be considered suspect.
        /// </summary>
        public FileSystemOwnerInfo CheckFileOwner(FileInfo fi)
        {
            try
            {
                var acl = fi.GetAccessControl(AccessControlSections.Owner);
                return CheckOwner(acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier);
            }
            catch
            {
                return new FileSystemOwnerInfo() { Name = "Unknown" };
            }
        }

        /// <summary>
        /// Common logic shared between folders and files
        /// </summary>
        /// <param name="owner"></param>
        /// <returns></returns>
        private FileSystemOwnerInfo CheckOwner(SecurityIdentifier? owner)
        {
            var info = new FileSystemOwnerInfo
            {
                Name = SecurityIdentifierToString(owner),
                Trusted = IsTrustedOwner(owner),
                Current = owner == CurrentUserSid.Value
            };
            return info;
        }

        /// <summary>
        /// Check who has access to the folder
        /// </summary>
        /// <param name="di"></param>
        /// <returns></returns>
        /// <exception cref="NotImplementedException"></exception>
        public FileSystemAccessInfo CheckDirectoryAccess(DirectoryInfo di)
        {
            try
            {
                var acl = di.GetAccessControl(AccessControlSections.Access);
                return CheckAccess(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)));
            } 
            catch
            {
                return new FileSystemAccessInfo
                {
                    Trusted = false,
                    Current = false,
                    OtherUsers = ["Unknown"]
                };
            }
        }

        /// <summary>
        /// Checks the access permissions for the specified file.
        /// </summary>
        /// <param name="fi">The file to check.</param>
        /// <returns>Information about the file system access permissions.</returns>The method is not implemented.
        public FileSystemAccessInfo CheckFileAccess(FileInfo fi) {
            try
            {
                var acl = fi.GetAccessControl(AccessControlSections.Access);
                return CheckAccess(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)));
            }
            catch
            {
                return new FileSystemAccessInfo
                {
                    Trusted = false,
                    Current = false,
                    OtherUsers = ["Unknown"]
                };
            }
        }

        /// <summary>
        /// Common logic shared between folders and files
        /// </summary>
        /// <param name="ruleCollection"></param>
        /// <returns></returns>
        private FileSystemAccessInfo CheckAccess(AuthorizationRuleCollection ruleCollection)
        {
            var info = new FileSystemAccessInfo
            {
                Trusted = false,
                Current = false,
                OtherUsers = []
            };
            foreach (FileSystemAccessRule rule in ruleCollection)
            {
                if (rule.AccessControlType != AccessControlType.Allow)
                {
                    continue;
                }
                if (IsTrustedOwner(rule.IdentityReference as SecurityIdentifier))
                {
                    info.Trusted = true;
                }
                else if (rule.IdentityReference == CurrentUserSid.Value)
                {
                    info.Current = true;
                }
                else if (!IsTrustedAccessor(rule.IdentityReference as SecurityIdentifier))
                {
                    info.OtherUsers = info.OtherUsers.Append(SecurityIdentifierToString(rule.IdentityReference as SecurityIdentifier)).Distinct();
                }
            }
            return info;
        }

        /// <summary>
        /// Ensures that the owner of the specified directory is set correctly.
        /// </summary>
        /// <param name="fi">The directory whose owner is to be fixed.</param>
        /// <exception cref="NotImplementedException">The method is not implemented.</exception>
        public void FixDirectoryOwner(DirectoryInfo fi)
        {   
            if (admin.IsAdmin || admin.IsSystem)
            {
                try
                {
                    var acl = fi.GetAccessControl(AccessControlSections.Owner);
                    acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                    fi.SetAccessControl(acl);
                    logger.Verbose("Changed owner of {path} to BUILTIN\\Administrators", fi.FullName);
                }
                catch (Exception ex)
                {
                    logger.Warning(ex, "Failed to change owner of {path} to BUILTIN\\Administrators", fi.FullName);
                    // Ignore errors, we cannot change the owner of this folder 
                }
            }
        }

        public void FixDirectoryAccess(DirectoryInfo di, bool legacy)
        {
            try
            {
                var acl = di.GetAccessControl(AccessControlSections.Access);
                if (acl.AreAccessRulesProtected == false)
                {
                    logger.Verbose("Disable access control list inheritance");
                    acl.SetAccessRuleProtection(true, true);
                    di.SetAccessControl(acl);
                    acl = di.GetAccessControl();
                }
                var modified = false;
                foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    var sid = rule.IdentityReference as SecurityIdentifier;
                    if (rule.AccessControlType != AccessControlType.Allow)
                    {
                        continue;
                    }
                    if (IsTrustedOwner(sid) || IsTrustedAccessor(sid) || (sid == CurrentUserSid.Value && !admin.IsAdmin))
                    {
                        continue;
                    }
                    // Legacy mode: we only remove BUILTIN\Users access. This is make sure that even with strict
                    // checks switched off, we keep the same security level that was already in place before.
                    if (!legacy || sid?.IsWellKnown(WellKnownSidType.BuiltinUsersSid) == true)
                    {
                        logger.Verbose("Removing {rule} access for {sid}", rule.FileSystemRights, SecurityIdentifierToString(sid));
                        acl.RemoveAccessRule(rule);
                        modified = true;
                    }
                }
                if (modified)
                {
                    di.SetAccessControl(acl);
                    logger.Verbose("Update access control list");
                }
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Failed to update access control list");
            }
        }

        /// <summary>
        /// We do not trust anyone as owner besides ourselves and the 
        /// local system, because the owner is allowed to change the ACL 
        /// and grant access to other users. If a folder is not owned by 
        /// a trusted user (yet) then all files inside should be considered
        /// suspect.
        /// </summary>
        /// <param name="owner"></param>
        /// <returns></returns>
        private static bool IsTrustedOwner(SecurityIdentifier? owner)
        {
            if (owner == null)
            {
                return false;
            }
            if (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Not one of the trusted owners, but also shouldn't count 
        /// towards "other users".
        /// </summary>
        /// <param name="owner"></param>
        /// <returns></returns>
        private static bool IsTrustedAccessor(SecurityIdentifier? owner)
        {
            if (owner == null)
            {
                return false;
            }
            if (owner.IsWellKnown(WellKnownSidType.CreatorOwnerSid) ||
                owner.IsWellKnown(WellKnownSidType.AccountDomainAdminsSid))
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Helper to get SecurityIdentifier of the CurrentUser
        /// </summary>
        private static Lazy<SecurityIdentifier?> CurrentUserSid { get; } = new Lazy<SecurityIdentifier?>(() => {
            using var user = WindowsIdentity.GetCurrent();
            return user == null ? throw new Exception("Unable to determine current user") : user.User;
        });

        /// <summary>
        /// Converts a security identifier to an NT account name.
        /// </summary>
        /// <param name="sid">The security identifier to convert.</param>
        /// <returns>The NT account name, or "unknown" when the identifier cannot be translated.</returns>
        private static string SecurityIdentifierToString(SecurityIdentifier? sid) => 
            sid?.Translate(typeof(NTAccount))?.ToString() ?? sid?.Value ?? "unknown";

    }
}