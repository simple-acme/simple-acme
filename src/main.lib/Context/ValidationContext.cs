using ACMESharp.Authorizations;
using ACMESharp.Protocol.Resources;
using Autofac;
using PKISharp.WACS.Clients.Acme;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Plugins;
using PKISharp.WACS.Plugins.Base;
using PKISharp.WACS.Plugins.Base.Options;
using PKISharp.WACS.Plugins.Interfaces;
using System;
using System.Collections.Generic;

namespace PKISharp.WACS.Context
{
    public class ValidationContextParameters(
        AuthorizationContext authorization,
        TargetPart targetPart,
        ValidationPluginOptions options,
        Plugin plugin)
    {
        public OrderContext OrderContext { get; } = authorization.Order;
        public ValidationPluginOptions Options { get; } = options;
        public TargetPart TargetPart { get; } = targetPart;
        public AuthorizationContext AuthorizationContext { get; } = authorization;
        public string Label { get; } = authorization.Label;
        public string Name { get; } = plugin.Name;
    }

    public class ValidationContext
    {
        public ValidationContext(
            ILifetimeScope scope,
            ValidationContextParameters parameters)
        {
            if (parameters.AuthorizationContext.Authorization.Identifier == null)
            {
                throw new InvalidOperationException("Missing authorization identifier.");
            }
            Identifier = Identifier.Parse(parameters.AuthorizationContext.Authorization.Identifier);
            Label = parameters.Label;
            TargetPart = parameters.TargetPart;
            AuthorizationContext = parameters.AuthorizationContext;
            OrderResult = parameters.OrderContext.OrderResult;
            Scope = scope;
            PluginName = parameters.Name;
            var backend = scope.Resolve<PluginBackend<IValidationPlugin, IValidationPluginCapability, ValidationPluginOptions>>();
            ValidationPlugin = backend.Backend;
            ChallengeTypes = backend.Capability.ChallengeTypes;
            Valid = parameters.AuthorizationContext.Authorization.Status == AcmeClient.AuthorizationValid;
        }
        public bool Valid { get; }
        public ILifetimeScope Scope { get; }
        public Identifier Identifier { get; }
        public string Label { get; }
        public IEnumerable<string> ChallengeTypes { get; }
        public string PluginName { get; }
        public OrderResult OrderResult { get; }
        public TargetPart? TargetPart { get; }
        public AuthorizationContext AuthorizationContext { get; set; }
        public AcmeChallenge? Challenge { get; set; }
        public IChallengeValidationDetails? ChallengeDetails { get; set; }
        public IValidationPlugin ValidationPlugin { get; set; }
    }

}
