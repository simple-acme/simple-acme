using System.Collections.Generic;
using System.IO;

namespace PKISharp.WACS.Configuration.Settings
{
    public interface IFolderHelperTools
    {
        FileSystemOwnerInfo CheckDirectoryOwner(DirectoryInfo di);
        FileSystemOwnerInfo CheckFileOwner(FileInfo fi);
        FileSystemAccessInfo CheckDirectoryAccess(DirectoryInfo di);
        FileSystemAccessInfo CheckFileAccess(FileInfo fi);
        void FixDirectoryOwner(DirectoryInfo di);
        void FixDirectoryAccess(DirectoryInfo di, bool legacy);
    }

    /// <summary>
    /// Represents the trust and ownership context for a folder.
    /// </summary>
    /// <param name="info">The directory to inspect.</param>
    public class FileSystemAccessInfo
    {
        /// <summary>
        /// Windows: trusted means SYSTEM or BUILTIN\Administrators, 
        /// the scheduled task will be able to read and write
        /// Linux: trusted means root or the current user, cronjob 
        /// should be able to read and write (assuming the cronjob is
        /// running as root or the current user)
        /// </summary>
        public bool Trusted { get; set; }
        /// <summary>
        /// Can the current user read and/or write to this object.
        /// </summary>
        public bool Current { get; set; }
        /// <summary>
        /// Can other users read and/or write to this object. 
        /// If so, the object is not considered secure.
        /// </summary>
        public IEnumerable<string>? OtherUsers { get; set; }
    }

    /// <summary>
    /// Represents theownership context for a folder.
    /// </summary>
    /// <param name="info">The directory to inspect.</param>
    public class FileSystemOwnerInfo
    {
        /// <summary>
        /// Name of the owner
        /// </summary>
        public string? Name { get; set; }
        /// <summary>
        /// Windows: trusted means SYSTEM or BUILTIN\Administrators, 
        /// the scheduled task will trust these 
        /// Linux: trusted means root or the current user, cronjob 
        /// will trust these (assuming the cronjob is running as root 
        /// or the current user)
        /// </summary>
        public bool Trusted { get; set; }
        /// <summary>
        /// Is the owner the current user
        /// </summary>
        public bool Current { get; set; }
    }
}
