using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1.X509;
using PKISharp.WACS.Extensions;
using PKISharp.WACS.UnitTests.Tests.AcmeClientTests;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;

namespace PKISharp.WACS.UnitTests.Tests.SettingsTests
{
    [TestClass]
    [OSCondition(OperatingSystems.Linux)]
    [SupportedOSPlatform("linux")]
    public class FilePermissionTests
    {
        private const UnixFileMode Others = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        private const UnixFileMode Everyone = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        private const UnixFileMode GroupWrite = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;

        private DirectoryInfo _root = null!;
        private string FilePath => Path.Combine(_root.FullName, "test");

        [TestInitialize]
        public void Init() => _root = Directory.CreateTempSubdirectory("wacs-mode-");

        [TestCleanup]
        public void Cleanup() => _root.Delete(true);

        public enum Method { PrivateSave, PfxSave, SafeWrite }

        private Task Write(Method method, string content) => method switch
        {
            Method.PrivateSave => new FileInfo(FilePath).PrivateSave(new MemoryStream(Encoding.UTF8.GetBytes(content))),
            Method.PfxSave => VerifyCertificateTests.CreateCertificate("example.com", new GeneralName(GeneralName.DnsName, "example.com")).PfxSave(FilePath, content),
            _ => FileInfoExtensions.SafeWrite(FilePath, content)
        };

        [TestMethod]
        [DataRow(Method.PrivateSave)]
        [DataRow(Method.PfxSave)]
        [DataRow(Method.SafeWrite)]
        public async Task NewFileNotAccessibleToOthers(Method method)
        {
            await Write(method, "a");
            var mode = File.GetUnixFileMode(FilePath);
            Assert.AreEqual(UnixFileMode.None, mode & Others);
            Assert.AreEqual(OwnerOnly, mode & OwnerOnly);
        }

        [TestMethod]
        [DataRow(Method.PrivateSave, OwnerOnly)]
        [DataRow(Method.PrivateSave, GroupWrite)]
        [DataRow(Method.PrivateSave, Everyone)]
        [DataRow(Method.PfxSave, OwnerOnly)]
        [DataRow(Method.PfxSave, GroupWrite)]
        [DataRow(Method.PfxSave, Everyone)]
        public async Task ExistingModePreserved(Method method, UnixFileMode mode)
        {
            await Write(method, "a");
            File.SetUnixFileMode(FilePath, mode);
            await Write(method, "b");
            Assert.AreEqual(mode, File.GetUnixFileMode(FilePath));
        }

        /// <summary>
        /// SafeWrite replaces the file by a new one, so that
        /// gets the same permissions as any other new file
        /// </summary>
        [TestMethod]
        [DataRow(OwnerOnly)]
        [DataRow(GroupWrite)]
        [DataRow(Everyone)]
        public async Task SafeWriteResetsMode(UnixFileMode mode)
        {
            await Write(Method.SafeWrite, "a");
            var expected = File.GetUnixFileMode(FilePath);
            File.SetUnixFileMode(FilePath, mode);
            await Write(Method.SafeWrite, "b");
            var actual = File.GetUnixFileMode(FilePath);
            Assert.AreEqual(expected, actual);
            Assert.AreEqual(UnixFileMode.None, actual & Others);
        }

        /// <summary>
        /// Group read access is meaningless if the file ends up in another group
        /// </summary>
        [TestMethod]
        [DataRow(Method.PrivateSave)]
        [DataRow(Method.PfxSave)]
        public async Task ExistingGroupPreserved(Method method)
        {
            var other = Run("id", "-G").Split(' ').FirstOrDefault(x => x != Run("id", "-g"));
            if (other == null)
            {
                Assert.Inconclusive("User is a member of one group only");
            }
            await Write(method, "a");
            Run("chgrp", other, FilePath);
            await Write(method, "b");
            Assert.AreEqual(other, Run("stat", "-c", "%g", FilePath));
        }

        private static string Run(string command, params string[] args)
        {
            using var process = Process.Start(new ProcessStartInfo(command, args) { RedirectStandardOutput = true })!;
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode);
            return output;
        }
    }
}
