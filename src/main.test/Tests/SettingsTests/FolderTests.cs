using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Configuration;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Extensions;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using System;
using System.Collections.Generic;
using System.Diagnostics;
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

        private readonly List<string> _junctions = [];

        [TestCleanup]
        public void Cleanup()
        {
            // Cannot be deleted recursively after their target is gone
            _junctions.ForEach(Directory.Delete);
            _root.Delete(true);
        }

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
            var uri = new Uri("https://acme.test/");
            if (serverSettings != null)
            {
                var server = _root.CreateSubdirectory(uri.CleanUri()!);
                File.WriteAllText(Path.Combine(server.FullName, "settings.json"), serverSettings);
            }
            WithGlobalSettings($$"""
                {
                    "Client": { "ConfigurationPath": {{JsonSerializer.Serialize(_root.FullName)}} },
                    "Acme": { "DefaultBaseUri": "{{uri}}", "RetryCount": 3 }
                }
                """, () =>
            {
                var service = new SettingsService(_log, MockContainer.TestScope().Resolve<ArgumentsParser>(), new FolderHelpers(_log, new Tools(true)));
                Assert.IsTrue(service.Current.Valid);
                Assert.AreEqual(expected, service.Current.Acme.RetryCount);
            });
        }

        [TestMethod]
        [DataRow("a", "a", true)]
        [DataRow("a/b/c", "a", true)]
        [DataRow("a/", "a", true)]
        [DataRow("a", "a/", true)]
        [DataRow("a/../a/./b", "a", true)]
        [DataRow("a", "a/b", false)]
        [DataRow("ab", "a", false)]
        [DataRow("a-log/b", "a", false)]
        [DataRow("a/../b", "a", false)]
        [DataRow("a/../ab", "a", false)]
        public void Inside(string path, string parent, bool expected) =>
            Assert.AreEqual(expected, FolderHelpers.IsInside($"{_root.FullName}/{path}", $"{_root.FullName}/{parent}"));

        [TestMethod]
        public void InsideCase() =>
            Assert.AreEqual(OperatingSystem.IsWindows(), FolderHelpers.IsInside(Path.Combine(_root.FullName, "A", "b"), Path.Combine(_root.FullName, "a")));

        [TestMethod]
        public void InsideRoot()
        {
            Assert.IsTrue(FolderHelpers.IsInside(_root.FullName, _root.Root.FullName));
            Assert.IsTrue(FolderHelpers.IsInside(_root.Root.FullName, _root.Root.FullName));
            Assert.IsFalse(FolderHelpers.IsInside(_root.Root.FullName, _root.FullName));
        }

        [TestMethod]
        public void InsideRelative()
        {
            Assert.IsTrue(FolderHelpers.IsInside(Path.Combine("a", "b"), Path.GetFullPath("a")));
            Assert.IsFalse(FolderHelpers.IsInside("a", _root.FullName));
        }

        /// <summary>
        /// Unable to compare, so nothing should be assumed
        /// </summary>
        [TestMethod]
        [DataRow("", "")]
        [DataRow("a", "")]
        [DataRow("", "a")]
        [DataRow("a\0", "a\0")]
        public void InsideInvalid(string path, string parent) => Assert.IsFalse(FolderHelpers.IsInside(path, parent));

        /// <summary>
        /// Links are followed, regardless of the level where they are found
        /// </summary>
        [TestMethod]
        public void InsideLink()
        {
            var inside = _root.CreateSubdirectory("inside");
            var outside = _root.CreateSubdirectory("outside");
            Link(Path.Combine(inside.FullName, "out"), outside.FullName);
            Link(Path.Combine(inside.FullName, "chain"), Path.Combine(inside.FullName, "out"));
            Link(Path.Combine(outside.FullName, "in"), inside.FullName);
            Assert.IsFalse(FolderHelpers.IsInside(Path.Combine(inside.FullName, "out"), inside.FullName));
            Assert.IsFalse(FolderHelpers.IsInside(Path.Combine(inside.FullName, "out", "new"), inside.FullName));
            Assert.IsFalse(FolderHelpers.IsInside(Path.Combine(inside.FullName, "chain", "new"), inside.FullName));
            Assert.IsTrue(FolderHelpers.IsInside(Path.Combine(inside.FullName, "chain", "new"), outside.FullName));
            Assert.IsTrue(FolderHelpers.IsInside(Path.Combine(outside.FullName, "in", "new"), inside.FullName));
            Assert.IsTrue(FolderHelpers.IsInside(Path.Combine(inside.FullName, "new"), Path.Combine(outside.FullName, "in")));
        }

        [TestMethod]
        public void InsideCircularLink()
        {
            var a = Path.Combine(_root.FullName, "a");
            var b = Path.Combine(_root.FullName, "b");
            Link(a, b);
            Link(b, a);
            Assert.IsFalse(FolderHelpers.IsInside(Path.Combine(a, "test"), a));
        }

        /// <summary>
        /// Create a link, using a junction for Windows because
        /// symbolic links require additional permissions there
        /// </summary>
        private void Link(string path, string target)
        {
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(path, target);
                return;
            }
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", path, target]) { RedirectStandardOutput = true })!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode);
            _junctions.Add(path);
        }

        /// <summary>
        /// Folders are only exempt from verification when
        /// located inside of one that was already verified
        /// </summary>
        [TestMethod]
        [DataRow("{0}/cache", false)]
        [DataRow("{0}-cache", true)]
        [DataRow("{0}/../cache", true)]
        public void CacheVerification(string cache, bool expected)
        {
            var uri = new Uri("https://acme.test/");
            var tools = new Tools(true);
            var path = $"{_root.FullName}/{string.Format(cache, uri.CleanUri())}".Replace('/', Path.DirectorySeparatorChar);
            WithGlobalSettings($$"""
                {
                    "Client": { "ConfigurationPath": {{JsonSerializer.Serialize(_root.FullName)}} },
                    "Cache": { "Path": {{JsonSerializer.Serialize(path)}} },
                    "Acme": { "DefaultBaseUri": "{{uri}}" }
                }
                """, () =>
            {
                var service = new SettingsService(_log, MockContainer.TestScope().Resolve<ArgumentsParser>(), new FolderHelpers(_log, tools));
                Assert.IsTrue(service.Current.Valid);
            });
            Assert.Contains(_root.FullName, tools.Checked);
            Assert.AreEqual(expected, tools.Checked.Contains(Path.GetFullPath(path)));
        }

        private static void WithGlobalSettings(string content, Action action)
        {
            var global = Path.Combine(VersionService.SettingsPath, "settings.json");
            var original = File.Exists(global) ? File.ReadAllBytes(global) : null;
            try
            {
                File.WriteAllText(global, content);
                action();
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
