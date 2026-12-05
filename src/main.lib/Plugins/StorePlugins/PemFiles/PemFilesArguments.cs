using PKISharp.WACS.Configuration;
using PKISharp.WACS.Configuration.Arguments;

namespace PKISharp.WACS.Plugins.StorePlugins
{
    internal class PemFilesArguments : BaseArguments
    {
        [CommandLine(Description = "Path to the folder where `.pem` files are exported.")]
        public string? PemFilesPath { get; set; }

        [CommandLine(Description = "Prefix to use for the `.pem` files, defaults to the common name.")]
        public string? PemFilesName { get; set; }

        [CommandLine(Description = "Password to set for the private key `.pem` file.", Secret = true)]
        public string? PemPassword { get; set; }
    }
}
