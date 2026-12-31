using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Configuration;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Extensions;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using static PKISharp.WACS.Configuration.Settings.FolderHelpers;

namespace PKISharp.WACS.UnitTests.Tests.SettingsTests
{
    [TestClass]
    public class FolderTests
    {
        private readonly Mock.Services.LogService _log = new(false);
        private readonly DirectoryInfo _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"wacs-folder-{Guid.NewGuid()}"));

        [TestCleanup]
        public void Cleanup() => _root.Delete(true);

        [TestMethod]
        [DataRow(true, VerificationLevel.Strict, true)]
        [DataRow(true, VerificationLevel.Basic, true)]
        [DataRow(false, VerificationLevel.Strict, false)]
        [DataRow(false, VerificationLevel.Basic, true)]
        public void Verification(bool trusted, VerificationLevel level, bool expected)
        {
            File.WriteAllText(Path.Combine(_root.FullName, "test.txt"), "");
            Assert.AreEqual(expected, new FolderHelpers(_log, new Tools(trusted)).EnsureFolder(_root.FullName, "test", level));
            Assert.AreEqual(expected, _log.ErrorMessages.IsEmpty);
        }

        /// <summary>
        /// A single folder that we cannot look into should not be fatal
        /// </summary>
        [TestMethod]
        [OSCondition(OperatingSystems.Windows)]
        [SupportedOSPlatform("windows")]
        public void Unreadable()
        {
            var tools = new Tools(false);
            var locked = _root.CreateSubdirectory("locked");
            var after = _root.CreateSubdirectory("other").CreateSubdirectory("nested");
            using var user = WindowsIdentity.GetCurrent();
            var rule = new FileSystemAccessRule(user.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var acl = locked.GetAccessControl();
            acl.AddAccessRule(rule);
            locked.SetAccessControl(acl);
            try
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(locked.GetFileSystemInfos);
                Assert.IsTrue(new FolderHelpers(_log, tools).EnsureFolder(_root.FullName, "test", VerificationLevel.Basic));
                Assert.Contains(after.FullName, tools.Checked);
            }
            finally
            {
                acl.RemoveAccessRule(rule);
                locked.SetAccessControl(acl);
            }
        }

        /// <summary>
        /// Settings for a specific server override the global ones
        /// </summary>
        [TestMethod]
        [DataRow("{\"Acme\":{\"RetryCount\":77}}", 77)]
        [DataRow(null, 3)]
        public void ServerSettings(string? serverSettings, int expected)
        {
            var global = Path.Combine(VersionService.SettingsPath, "settings.json");
            var original = File.Exists(global) ? File.ReadAllBytes(global) : null;
            try
            {
                var uri = new Uri("https://acme.test/");
                File.WriteAllText(global, $$"""
                    {
                        "Client": { "ConfigurationPath": {{JsonSerializer.Serialize(_root.FullName)}} },
                        "Acme": { "DefaultBaseUri": "{{uri}}", "RetryCount": 3 }
                    }
                    """);
                if (serverSettings != null)
                {
                    var server = _root.CreateSubdirectory(uri.CleanUri()!);
                    File.WriteAllText(Path.Combine(server.FullName, "settings.json"), serverSettings);
                }
                var service = new SettingsService(_log, MockContainer.TestScope().Resolve<ArgumentsParser>(), new FolderHelpers(_log, new Tools(true)));
                Assert.IsTrue(service.Current.Valid);
                Assert.AreEqual(expected, service.Current.Acme.RetryCount);
            }
            finally
            {
                if (original == null)
                {
                    File.Delete(global);
                }
                else
                {
                    File.WriteAllBytes(global, original);
                }
            }
        }

        private sealed class Tools(bool trusted) : IFolderHelperTools
        {
            public List<string> Checked { get; } = [];

            private FileSystemOwnerInfo Owner(FileSystemInfo info)
            {
                Checked.Add(info.FullName);
                return new() { Trusted = trusted, Name = "test" };
            }
            private static FileSystemAccessInfo Access => new() { Trusted = true, OtherUsers = [] };
            public FileSystemOwnerInfo CheckDirectoryOwner(DirectoryInfo di) => Owner(di);
            public FileSystemOwnerInfo CheckFileOwner(FileInfo fi) => Owner(fi);
            public FileSystemAccessInfo CheckDirectoryAccess(DirectoryInfo di) => Access;
            public FileSystemAccessInfo CheckFileAccess(FileInfo fi) => Access;
            public void FixDirectoryOwner(DirectoryInfo di) { }
            public void FixDirectoryAccess(DirectoryInfo di, bool legacy) { }
        }
    }
}
