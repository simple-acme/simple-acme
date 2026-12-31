using ACMESharp;
using ACMESharp.Protocol;
using ACMESharp.Protocol.Resources;
using PKISharp.WACS.Configuration;
using PKISharp.WACS.Configuration.Arguments;
using PKISharp.WACS.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace PKISharp.WACS.Clients.Acme
{
    [JsonSerializable(typeof(AccountSigner))]
    [JsonSerializable(typeof(AccountDetails))]
    [JsonSerializable(typeof(ServiceDirectory))]
    [JsonSerializable(typeof(AcmeOrderDetails))]
    internal partial class AcmeClientJson : JsonSerializerContext
    {
        public static AcmeClientJson Insensitive { get; } = new AcmeClientJson(new JsonSerializerOptions() { PropertyNameCaseInsensitive = true });
    }

    /// <summary>
    /// Main class that talks to the ACME server
    /// </summary>
    internal class AcmeClientManager(
        IInputService inputService,
        ArgumentsParser arguments,
        ILogService log,
        IAcmeLogger acmeLogger,
        ISettings settings,
        AccountManager accountManager,
        IProxyService proxy,
        AcmeCredentialReader acmeCredentials)
    {

        private AcmeProtocolClient? _anonymousClient;
        private readonly Dictionary<string, AcmeClient> _authorizedClients = [];

        /// <summary>
        /// Load the directory and create AcmeProtocolClient that we will use
        /// to setup new accounts using anonymous context (or EAB)
        /// </summary>
        /// <returns></returns>
        private async Task<AcmeProtocolClient> CreateAnonymousClient()
        {
            var httpClient = await proxy.GetHttpClient(settings.Acme.ValidateServerCertificate);
            httpClient.BaseAddress = settings.BaseUri;
            httpClient.MaxResponseContentBufferSize = RequestLogger.MaxResponseSize;
            log.Verbose("Constructing ACME protocol client...");
            var client = new AcmeProtocolClient(httpClient, acmeLogger, usePostAsGet: settings.Acme.PostAsGet);
            client.Directory = await EnsureServiceDirectory(client);
            return client;
        }

        /// <summary>
        /// Get server metadata
        /// </summary>
        /// <returns></returns>
        internal async Task<DirectoryMeta?> GetMetaData()
        {
            // Create anonymous client if we need it
            _anonymousClient ??= await CreateAnonymousClient();
            return _anonymousClient.Directory.Meta;
        }

        /// <summary>
        /// Load the real client that will be used for validation etc.
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        /// <exception cref="Exception"></exception>
        internal async Task<AcmeClient> CreateAuthorizedClient(RunLevel runLevel, string? name = null)
        {
            // Create anonymous client if we need it
            _anonymousClient ??= await CreateAnonymousClient();

            // Try to load prexisting account
            var account = accountManager.LoadAccount(name);
            if (account != null)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    log.Information("Using existing named ACME account {named}: {kid}", name, account.Details.Kid);
                }
                else
                {
                    log.Information("Using existing default ACME account: {kid}", account.Details.Kid);
                }
            }
            else
            {
                log.Verbose("No account found, creating new one");
                account = await SetupAccount(_anonymousClient, runLevel);
                if (account == null)
                {
                    throw new Exception("AcmeClient was unable to find or create an account");
                }
                if (!string.IsNullOrWhiteSpace(name))
                {
                    log.Information("Created new named ACME account {named}: {kid}", name, account.Details.Kid);
                }
                else
                {
                    log.Information("Created new default ACME account: {kid}", account.Details.Kid);
                }
                // Save newly created account to disk
                await accountManager.StoreAccount(account, name);
            }

            // Create authorized account
            var httpClient = await proxy.GetHttpClient(settings.Acme.ValidateServerCertificate);
            httpClient.MaxResponseContentBufferSize = RequestLogger.MaxResponseSize;
            var ret = new AcmeClient(httpClient, log, acmeLogger, settings, _anonymousClient.Directory, account);
            return ret;
        }

        /// <summary>
        /// Guess where we might find the service directory, based on the base URI 
        /// </summary>
        /// <returns></returns>
        internal List<string> GetDirectorUrls()
        {
            var urlsToTry = new List<string>([""]);
            if (settings.BaseUri.Host.EndsWith(".letsencrypt.org") &&
                string.IsNullOrEmpty(settings.BaseUri.PathAndQuery.TrimEnd('/')))
            {
                // For Let's Encrypt, try the /directory endpoint first,
                // because historically we have only configured the host
                // name (e.g. https://acme-v02.api.letsencrypt.org/)
                urlsToTry.Insert(0, "directory");
            }
            else
            {
                // For other ACME providers, try the user specified endpoint
                // first,but offer fallback to /directory for backwards
                // compatiblity with how the client used to behave.
                urlsToTry.Insert(1, "directory");
            }
            return urlsToTry;
        }

        /// <summary>
        /// Make sure that we find a service directory
        /// </summary>
        /// <param name="client"></param>
        /// <returns></returns>
        private async Task<ServiceDirectory> EnsureServiceDirectory(AcmeProtocolClient client)
        {
            ServiceDirectory? directory;
            foreach (var urlToTry in GetDirectorUrls())
            {
                try
                {
                    log.Debug("Getting service directory from {url}...", string.IsNullOrWhiteSpace(urlToTry) ? settings.BaseUri : "/" + urlToTry);
                    directory = await client.Backoff(async () => await client.GetDirectoryAsync(urlToTry), log);
                    if (directory != null)
                    {
                        return directory;
                    }
                }
                catch
                {
                }
            }
            throw new Exception("Unable to get service directory");
        }

        /// <summary>
        /// Get AcmeClient using the default account
        /// </summary>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        internal async Task<AcmeClient> GetClient(RunLevel runLevel, string? name = null)
        {
            var key = name ?? "";
            if (_authorizedClients.TryGetValue(key, out var value))
            {
                return value;
            }
            var ret = await CreateAuthorizedClient(runLevel, name) ?? throw new InvalidOperationException("Failed to initialize Acme client");
            _authorizedClients.Add(key, ret);
            return ret;
        }

        /// <summary>
        /// Setup a new ACME account
        /// </summary>
        /// <param name="client"></param>
        /// <returns></returns>
        private async Task<Account?> SetupAccount(AcmeProtocolClient client, RunLevel runLevel)
        {
            // Accept the terms of service, if defined by the server
            var tosUrl = client.Directory?.Meta?.TermsOfService;
            if (!string.IsNullOrWhiteSpace(tosUrl))
            {
                var tosFile = await DownloadTos(client);
                if (!await AcceptTos(tosUrl, tosFile, runLevel))
                {
                    return null;
                }
            }

            var eabRequired = client.Directory?.Meta?.ExternalAccountRequired ?? false;
            var eabArgs = await acmeCredentials.FromArguments();

            // Warn about unneeded EAB
            if (!eabRequired && eabArgs != null)
            {
                inputService.CreateSpace();
                inputService.Show(null, "You have provided an external account binding key, even though " +
                    "the server does not indicate that this is required. We will attempt to register " +
                    "using this key anyway.");
                inputService.CreateSpace();
            }

            // Get EAB if required by the server
            if (eabRequired && eabArgs == null)
            {
                eabArgs = (settings.BaseUri.Host.Contains("zerossl.com")
                    ? await acmeCredentials.GetZeroSsl(runLevel)
                    : await acmeCredentials.GetRegular(runLevel)) ??
                    throw new Exception("Unable to retrieve required credentials");
            }

            // Get contacts 
            var contacts = eabArgs?.Contact != null ? 
                [eabArgs.Contact] 
                : await acmeCredentials.GetContacts(runLevel);

            var newAccount = accountManager.NewAccount();
            AccountDetails newAccountDetails;
            try
            {
                newAccountDetails = await CreateAccount(client, newAccount.Signer, contacts, eabArgs);
            }
            catch (AcmeProtocolException apex)
            {
                // Some non-ACME compliant server may not support ES256 or other
                // algorithms, so attempt fallback to RS256
                if (apex.ProblemType == ProblemType.BadSignatureAlgorithm && newAccount.Signer.KeyType != "RS256")
                {
                    newAccount = accountManager.NewAccount("RS256");
                    newAccountDetails = await CreateAccount(client, newAccount.Signer, contacts, eabArgs);
                }
                else
                {
                    throw;
                }
            }
            catch (Exception ex)
            {
                log.Error(ex, "Error creating account");
                return null;
            }
            if (newAccountDetails == default)
            {
                return null;
            }
            return new Account(newAccountDetails, newAccount.Signer);
        }

        /// <summary>
        /// Attempt to create an account using specific parameters
        /// </summary>
        /// <param name="client"></param>
        /// <param name="signer"></param>
        /// <param name="contacts"></param>
        /// <param name="eabAlg"></param>
        /// <param name="eabKid"></param>
        /// <param name="eabKey"></param>
        /// <returns></returns>
        private async Task<AccountDetails> CreateAccount(
            AcmeProtocolClient client, AccountSigner signer,
            string[]? contacts, EabCredential? eabCredential)
        {
            if (client.Account != null)
            {
                throw new Exception("Client already has an account!");
            }
            ExternalAccountBinding? externalAccount = null;
            if (eabCredential != null)
            {
                externalAccount = new ExternalAccountBinding(
                    eabCredential.Algorithm,
                    signer.JwsTool().ExportEab(),
                    eabCredential.KeyIdentifier,
                    eabCredential.Key,
                    client.Directory?.NewAccount ?? "");
            }
            await client.ChangeAccountKeyAsync(signer.JwsTool());
            return await client.Retry(
                () => client.CreateAccountAsync(
                    contacts,
                    termsOfServiceAgreed: true,
                    externalAccountBinding: externalAccount?.Payload() ?? null), log);
        }

        /// <summary>
        /// Save a copy of the terms of service to the configuration folder
        /// </summary>
        /// <param name="client"></param>
        /// <returns>Path to the file, or null when there is no local copy that is suitable for display</returns>
        private async Task<string?> DownloadTos(AcmeProtocolClient client)
        {
            try
            {
                var terms = await client.GetTermsOfServiceAsync();
                if (terms?.FileName == null)
                {
                    log.Warning("Terms of service not saved, because they are not in a supported format");
                    return null;
                }
                var path = Path.Combine(settings.Client.ConfigurationPath, terms.FileName);
                log.Verbose("Writing terms of service to {path}", path);
                await File.WriteAllBytesAsync(path, terms.Content);
                if (terms.IsHtml)
                {
                    // Web pages should be viewed at their original location
                    // instead of being opened from the local disk
                    log.Information("Source of the terms of service saved to {path}", path);
                    return null;
                }
                return path;
            }
            catch (Exception ex)
            {
                log.Error(ex, "Error getting terms of service");
                return null;
            }
        }

        /// <summary>
        /// Ask the user to accept the terms of service dictated 
        /// by the ACME service operator
        /// </summary>
        /// <param name="url">Location of the terms according to the server</param>
        /// <param name="file">Local copy of the terms, if available</param>
        /// <param name="runLevel"></param>
        /// <returns></returns>
        private async Task<bool> AcceptTos(string url, string? file, RunLevel runLevel)
        {
            var tosPath = file ?? url;
            if (arguments.GetArguments<AccountArguments>()?.AcceptTos ?? false)
            {
                return true;
            }
            if (runLevel.HasFlag(RunLevel.Unattended))
            {
                log.Error("Please review terms of service at {tosPath} and add {accepttos} to your command line if you agree.", tosPath, "--accepttos");
                return false;
            }
            inputService.CreateSpace();
            inputService.Show($"Terms of service", tosPath);
            inputService.CreateSpace();
            if (file != null && await inputService.PromptYesNo($"Open in default application?", false))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = file,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    log.Error(ex, "Unable to start application");
                }
            }
            return await inputService.PromptYesNo($"Do you agree with the terms?", true);
        }

        /// <summary>
        /// Update email address for the current account
        /// </summary>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        internal async Task ChangeContacts(RunLevel runLevel, string? name = null)
        {
            var client = await GetClient(runLevel, name);
            var contacts = await acmeCredentials.GetContacts(runLevel);
            var newDetails = await client.UpdateAccountAsync(contacts);
            if (newDetails.Payload != null)
            {
                client.Account.Details = newDetails;
                await accountManager.StoreAccount(client.Account, name);
            }
        }

        /// <summary>
        /// Deactivate the current account, which will prevent it from being used for future requests.
        /// </summary>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        internal async Task Deactivate(RunLevel runLevel, string? name = null)
        {
            var client = await GetClient(runLevel, name);
            var newDetails = await client.DeactivateAccount();
            if (newDetails.Payload != null)
            {
                await accountManager.Delete(name);
            }
        }
    }
}