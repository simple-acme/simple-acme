using PKISharp.WACS.Configuration;
using PKISharp.WACS.Configuration.Arguments;

namespace PKISharp.WACS.Plugins.ValidationPlugins
{
    public class GodaddyArguments : BaseArguments
    {
        [CommandLine(Description = "GoDaddy personal access token for Domains v3 (domains.domain:read and domains.dns:update). Use instead of --apikey and --apisecret.", Secret = true)]
        public string? Pat { get; set; }

        [CommandLine(Description = "GoDaddy API key.", Secret = true)]
        public string? ApiKey { get; set; }

        [CommandLine(Description = "GoDaddy API secret.", Secret = true)]
        public string? ApiSecret { get; set; }
    }
}
