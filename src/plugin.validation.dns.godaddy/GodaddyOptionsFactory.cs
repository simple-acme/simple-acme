using PKISharp.WACS.Configuration;
using PKISharp.WACS.Plugins.Base.Factories;
using PKISharp.WACS.Services;
using PKISharp.WACS.Services.Serialization;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PKISharp.WACS.Plugins.ValidationPlugins.Dns
{
    /// <summary>
    /// Godaddy DNS validation
    /// </summary>
    internal class GodaddyOptionsFactory(ArgumentsInputService arguments) : PluginOptionsFactory<GodaddyOptions>
    {
        private ArgumentResult<ProtectedString?> Pat => arguments.GetProtectedString<GodaddyArguments>(a => a.Pat);
        private ArgumentResult<ProtectedString?> ApiKey => arguments.GetProtectedString<GodaddyArguments>(a => a.ApiKey);
        private ArgumentResult<ProtectedString?> ApiSecret => arguments.GetProtectedString<GodaddyArguments>(a => a.ApiSecret);

        public override Task<GodaddyOptions?> Aquire(IInputService input, RunLevel runLevel) => Create(input);
        public override Task<GodaddyOptions?> Default() => Create(null);

        private async Task<GodaddyOptions?> Create(IInputService? input)
        {
            var pat = await Pat.GetValue();
            var key = ApiKey;
            var secret = ApiSecret;
            var hasClassic = await key.GetValue() != null || await secret.GetValue() != null;
            if (pat != null && hasClassic)
            {
                throw new ArgumentException("Use either --pat or --apikey and --apisecret for GoDaddy.");
            }
            if (pat != null)
            {
                return new GodaddyOptions { Pat = pat };
            }
            if (!hasClassic && input == null)
            {
                throw new ArgumentException("GoDaddy requires --pat or both --apikey and --apisecret.");
            }
            if (!hasClassic && input != null && await input.PromptYesNo("Use a GoDaddy personal access token (Domains v3)?", true))
            {
                return new GodaddyOptions
                {
                    Pat = await Pat.Required().Interactive(input).WithLabel("GoDaddy personal access token").GetValue()
                };
            }

            if (input != null)
            {
                key.Interactive(input);
                secret.Interactive(input);
            }
            return new GodaddyOptions
            {
                ApiKey = await key.Required().GetValue(),
                ApiSecret = await secret.Required().GetValue(),
            };
        }

        public override IEnumerable<(CommandLineAttribute, object?)> Describe(GodaddyOptions options)
        {
            if (options.Pat != null)
            {
                yield return (Pat.Meta, options.Pat);
                yield break;
            }
            yield return (ApiKey.Meta, options.ApiKey);
            yield return (ApiSecret.Meta, options.ApiSecret);
        }
    }
}
