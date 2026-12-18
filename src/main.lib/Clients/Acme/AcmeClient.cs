using ACMESharp;
using ACMESharp.Authorizations;
using ACMESharp.Crypto;
using ACMESharp.Protocol;
using ACMESharp.Protocol.Resources;
using Org.BouncyCastle.Asn1.X509;
using PKISharp.WACS.Context;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace PKISharp.WACS.Clients.Acme
{
    /// <summary>
    /// Main class that talks to the ACME server
    /// </summary>
    internal class AcmeClient 
    {
        /// <summary>
        /// https://tools.ietf.org/html/rfc8555#section-7.1.6
        /// </summary>
        public const string OrderPending = "pending"; // new order
        public const string OrderReady = "ready"; // all authorizations done
        public const string OrderProcessing = "processing"; // busy issuing
        public const string OrderInvalid = "invalid"; // validation/order error
        public const string OrderValid = "valid"; // certificate issued

        public const string AuthorizationValid = "valid";
        public const string AuthorizationInvalid = "invalid";
        public const string AuthorizationPending = "pending";
        public const string AuthorizationProcessing = "processing";

        public const string ChallengeValid = "valid";

        private readonly ILogService _log;
        private readonly ISettings _settings;
        private readonly AcmeProtocolClient _client;

        /// <summary>
        /// Which account is this client authorized for
        /// </summary>
        public Account Account { get; private set; }

        /// <summary>
        /// Service directory for this client
        /// </summary>
        public ServiceDirectory Directory => _client.Directory;

        public AcmeClient(
            HttpClient httpClient,
            ILogService log,
            IAcmeLogger acmeLogger,
            ISettings settings,
            ServiceDirectory directory,
            Account account)
        {
            _log = log;
            _settings = settings;
            httpClient.BaseAddress = settings.BaseUri;
            _client = new AcmeProtocolClient(httpClient, acmeLogger, usePostAsGet: _settings.Acme.PostAsGet)
            {
                Directory = directory,
                Signer = account.Signer.JwsTool(),
                Account = account.Details
            };
            Account = account;
        }

        /// <summary>
        /// Create a new order
        /// </summary>
        /// <param name="identifiers"></param>
        /// <returns></returns>
        /// <exception cref="NotImplementedException"></exception>
        internal async Task<AcmeOrderDetails> CreateOrder(IEnumerable<Identifier> identifiers, OrderParameters parameters)
        {
            _log.Verbose("Creating order for identifiers: {identifiers} (notAfter: {notAfter}, previous: {previous}, profile: {profile})",
                identifiers.Select(x => x.Value),
                parameters.NotAfter,
                parameters.Replaces?.Thumbprint ?? "[none]",
                parameters.Profile ?? "[default]");

            var acmeIdentifiers = identifiers.Select(i => new AcmeIdentifier()
            {
                Type = i.Type switch
                {
                    IdentifierType.DnsName => "dns", // rfc8555
                    IdentifierType.IpAddress => "ip", // rfc8738
                    _ => throw new NotImplementedException($"Identifier {i.Type} is not supported")
                },
                Value = i switch
                {
                    DnsIdentifier dns => dns.Host.Punycode,
                    _ => i.Value
                }
            });
            // Only include the "replaces" field on the order
            // when the server indicates that it supports ARI.
            var replaces = default(string?);
            if (_client.Directory.RenewalInfo != null && parameters.Replaces != null)
            {
                replaces = CertificateId(parameters.Replaces);
            }
            return await _client.Retry(() => _client.CreateOrderAsync(acmeIdentifiers, replaces, notAfter: parameters.NotAfter, profile: parameters.Profile), _log);
        }

        /// <summary>
        /// Get authorization details
        /// </summary>
        /// <param name="url"></param>
        /// <returns></returns>
        internal async Task<AcmeAuthorization> GetAuthorizationDetails(string url) =>
            await _client.Retry(() => _client.GetAuthorizationDetailsAsync(url), _log);

        /// <summary>
        /// Get challenge details
        /// </summary>
        /// <param name="url"></param>
        /// <returns></returns>
        internal async Task<AcmeChallenge> GetChallengeDetails(string url) =>
            await _client.Retry(() => _client.GetChallengeDetailsAsync(url), _log);

        /// <summary>
        /// Decode the challenge
        /// </summary>
        /// <param name="auth"></param>
        /// <param name="challenge"></param>
        /// <returns></returns>
        /// <exception cref="NotSupportedException"></exception>
        internal IChallengeValidationDetails DecodeChallengeValidation(AcmeAuthorization auth, AcmeChallenge challenge)
        {
            if (challenge.Type == null)
            {
                throw new NotSupportedException("Missing challenge type");
            }
            return AuthorizationDecoder.DecodeChallengeValidation(auth, challenge.Type, _client.Signer, null, null);
        }

        /// <summary>
        /// Answer the challenge
        /// </summary>
        /// <param name="challenge"></param>
        /// <returns></returns>
        /// <exception cref="NotSupportedException"></exception>
        internal async Task<AcmeChallenge> AnswerChallenge(AuthorizationContext auth, AcmeChallenge challenge)
        {
            // Have to loop to wait for server to stop being pending
            if (challenge.Url == null)
            {
                throw new NotSupportedException("Missing challenge url");
            }
            await _client.Retry(() => _client.AnswerChallengeAsync(challenge.Url), _log);
            var tries = 1;
            do
            {
                await Task.Delay(_settings.Acme.RetryInterval * 1000);
                _log.Debug("Refreshing authorization (try {tries}/{count})", tries, _settings.Acme.RetryCount);
                var updatedAuth = await _client.Retry(() => _client.GetAuthorizationDetailsAsync(auth.Uri), _log);
                if (updatedAuth != null)
                {
                    auth.Authorization = updatedAuth;
                    var updatedChallenge = updatedAuth?.Challenges?.FirstOrDefault(c => c.Url == challenge.Url);
                    if (updatedChallenge != null && challenge.Url != null)
                    {
                        challenge = updatedChallenge;
                    }
                }
                tries += 1;
                if (tries > _settings.Acme.RetryCount)
                {
                    break;
                }
            } 
            while (challenge.Status == AuthorizationPending || challenge.Status == AuthorizationProcessing);
            return challenge;
        }

        /// <summary>
        /// Get pre-existing orders (if any)
        /// </summary>
        /// <param name="url"></param>
        /// <returns></returns>
        internal async Task<AcmeOrders?> GetOrders()
            => await _client.Retry(() => _client.GetOrdersAsync(_client.Account?.Payload.Orders), _log);

        /// <summary>
        /// Get order status
        /// </summary>
        /// <param name="url"></param>
        /// <returns></returns>
        internal async Task<AcmeOrderDetails> GetOrderDetails(string url)
            => await _client.Retry(() => _client.GetOrderDetailsAsync(url), _log);

        /// <summary>
        /// Refresh the order while it remains in a transient state.
        /// </summary>
        private async Task<AcmeOrder> WaitWhileOrderStatus(string url, AcmeOrder order, string initial, string expected)
        {
            for (var attempt = 1; attempt <= _settings.Acme.RetryCount; attempt++)
            {
                _log.Debug("Waiting for order to get {expected} ({tries}/{count})", expected, attempt, _settings.Acme.RetryCount);
                await Task.Delay(_settings.Acme.RetryInterval * 1000);
                var acmeOrderDetails = await GetOrderDetails(url);
                order = acmeOrderDetails.Payload;
                if (order.Status != initial)
                {
                    // Status changed to something other than the initial state, so we can stop waiting.
                    break;
                }
            }
            return order;
        }

        /// <summary>
        /// Deactive the authorization (in case of failure)
        /// </summary>
        /// <param name="url"></param>
        /// <returns></returns>
        internal async Task DeactivateAuthorization(string url) => 
            await _client.Retry(() => _client.DeactivateAuthorizationAsync(url), _log);

        /// <summary>
        /// Deactivate an account
        /// </summary>
        /// <param name="url"></param>
        /// <returns></returns>
        internal async Task<AccountDetails> DeactivateAccount() =>
            await _client.Retry(() => _client.DeactivateAccountAsync(), _log);

        /// <summary>
        /// Finalize an authorized order as described in RFC 8555 section 7.4.
        /// </summary>
        /// <param name="details"></param>
        /// <param name="csr"></param>
        /// <returns></returns>
        internal async Task<AcmeOrderDetails> SubmitCsr(AcmeOrderDetails details, byte[] csr)
        {
            var url = details.OrderUrl ?? throw new InvalidOperationException("Missing order URL");
          
            // The authorizations are complete. Some servers need another order
            // refresh before they are ready to accept the CSR.
            if (details.Payload.Status == OrderPending && string.IsNullOrEmpty(details.Payload.Finalize))
            {
                details.Payload = await WaitWhileOrderStatus(url, details.Payload, initial: OrderPending, expected: OrderReady);
            }
            try
            {
                details.Payload = await Finalize(details, csr);
            }
            catch (AcmeProtocolException ex) when (ex.ProblemType == ProblemType.OrderNotReady)
            {
                var newDetails = await GetOrderDetails(url);
                details.Payload = newDetails.Payload;
                if (details.Payload.Status == OrderPending)
                {
                    details.Payload = await WaitWhileOrderStatus(url, details.Payload, initial: OrderPending, expected: OrderReady);
                }
                if (details.Payload.Status == OrderReady)
                {
                    details.Payload = await Finalize(details, csr);
                }
            }

            // Wait for processing
            if (details.Payload.Status == OrderProcessing)
            {
                details.Payload = await WaitWhileOrderStatus(url, details.Payload, initial: OrderProcessing, expected: OrderValid);
            }   
            return details;
        }

        /// <summary>
        /// Actually submit the finalize call
        /// </summary>
        /// <param name="details"></param>
        /// <param name="csr"></param>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        private async Task<AcmeOrder> Finalize(AcmeOrderDetails details, byte[] csr)
        {
            _log.Verbose("Submitting CSR");
            var newDetails = await _client.Retry(() => _client.FinalizeOrderAsync(details, csr), _log);
            return newDetails.Payload;
        }

        /// <summary>
        /// Get certificate details
        /// </summary>
        /// <param name="order"></param>
        /// <returns></returns>
        internal async Task<AcmeCertificate> GetCertificate(AcmeOrderDetails order) => 
            await _client.Retry(() => _client.GetOrderCertificateExAsync(order), _log);

        /// <summary>
        /// Download certificate bytes
        /// </summary>
        /// <param name="url"></param>
        /// <returns></returns>
        internal async Task<byte[]> GetCertificate(string url)
        {
            return await _client.Retry(async () => {
                var response = await _client.GetAsync(url);
                return await response.Content.ReadAsByteArrayAsync();
            }, _log);
        }

        /// <summary>
        /// Revoke a certificate
        /// </summary>
        /// <param name="crt"></param>
        /// <returns></returns>
        internal async Task<bool> RevokeCertificate(byte[] crt) => 
            await _client.Retry(() => _client.RevokeCertificateAsync(crt, RevokeReason.Unspecified), _log);

        /// <summary>
        /// Get renewal info for a certificate
        /// </summary>
        /// <param name="crt"></param>
        /// <returns></returns>
        internal async Task<AcmeRenewalInfo?> GetRenewalInfo(ICertificateInfo certificate)
        {
            // Try to get renewalInfo from the server
            if (string.IsNullOrWhiteSpace(_client.Directory.RenewalInfo))
            {
                return null;
            }
            return await _client.Retry(() => _client.GetRenewalInfo(CertificateId(certificate)), _log);
        }

        /// <summary>
        /// Certificate identifier for ARI requests
        /// </summary>
        /// <param name="certificate"></param>
        /// <returns></returns>
        private static string CertificateId(ICertificateInfo certificate)
        {
            var serialBytes = certificate.Leaf.SerialNumber.ToByteArray();
            var keyAuth = AuthorityKeyIdentifier.GetInstance(certificate.Leaf.GetExtensionValue(X509Extensions.AuthorityKeyIdentifier).GetOctets());
            var keyAuthBytes = keyAuth.KeyIdentifier.GetOctets();
            var serial = Base64Tool.UrlEncode([.. serialBytes]);
            var keyauth = Base64Tool.UrlEncode([.. keyAuthBytes]);
            return $"{keyauth}.{serial}";
        }

        /// <summary>
        /// Check account details
        /// </summary>
        /// <returns></returns>
        internal async Task<AccountDetails> CheckAccount() =>
            await _client.Retry(() => _client.CheckAccountAsync(), _log);

        /// <summary>
        /// Update contacts
        /// </summary>
        /// <param name="contacts"></param>
        /// <returns></returns>
        internal async Task<AccountDetails> UpdateAccountAsync(string[]? contacts) =>
            await _client.Retry(() => _client.UpdateAccountAsync(contacts), _log);
    }
}
