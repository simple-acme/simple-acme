using Autofac;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.Plugins.NotificationPlugins;
using PKISharp.WACS.Services.Interfaces;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PKISharp.WACS.Services
{
    internal class NotificationService(
        ILifetimeScope scope,
        ILogService log,
        ISettings settings,
        IPluginService pluginService)
    {
        private readonly ILogService _log = log;
        private readonly ISettings _settings = settings;
        private readonly IEnumerable<INotificationTarget> _targets = [.. pluginService.
                GetNotificationTargets().
                Select(b => scope.Resolve(b.Backend)).
                OfType<INotificationTarget>()];

        /// <summary>
        /// Decide which plugins to trigger for notification
        /// </summary>
        private IEnumerable<INotificationTarget> EnabledTargets
        {
            get
            {
                var ret = _targets.Where(t => !t.State.Disabled);
                if (_settings.Valid)
                {
                    // Regular operation, send to all enabled targets
                    return ret;
                }
                else
                {
                    // With invalid settings, we will only allow
                    // email notifications to be sent, because it
                    // is too risky to allow a script to be executed
                    // or custom plugin assembly to be called when the
                    // settings folder is potentially compromised.
                    return ret.Where(t => t is NotificationTargetEmail);
                }
            }
        }

        /// <summary>
        /// Handle created notification
        /// </summary>
        /// <param name="runLevel"></param>
        /// <param name="renewal"></param>
        internal async Task NotifyCreated(Renewal renewal, IEnumerable<MemoryEntry> log)
        {
            _log.Information(
                LogType.All, 
                "Certificate {friendlyName} created", 
                renewal.LastFriendlyName);
            // Targets log while sending, so give them all the same fixed copy
            var snapshot = log.ToList();
            foreach (var target in EnabledTargets.Where(t => t.NotifyOnSuccess))
            {
                try
                {
                    await target.SendCreated(renewal, snapshot);
                } 
                catch (Exception ex)
                {
                    _log.Error(ex, "Unable to send notification using {n}", target.Label);
                }
            }
        }

        /// <summary>
        /// Handle success notification
        /// </summary>
        /// <param name="runLevel"></param>
        /// <param name="renewal"></param>
        internal async Task NotifySuccess(Renewal renewal, IEnumerable<MemoryEntry> log)
        {
            var withErrors = log.Any(l => l.Level == LogEventLevel.Error);
            _log.Information(
                LogType.All, 
                "Renewal for {friendlyName} succeeded" + (withErrors ? " with errors" : ""),
                renewal.LastFriendlyName);
            // Targets log while sending, so give them all the same fixed copy
            var snapshot = log.ToList();
            foreach (var target in EnabledTargets.Where(t => withErrors || t.NotifyOnSuccess))
            {
                try
                {
                    await target.SendSuccess(renewal, snapshot);
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Unable to send notification using {n}", target.Label);
                }
            }
        }

        /// <summary>
        /// Handle failure notification for a specific renewal
        /// </summary>
        /// <param name="runLevel"></param>
        /// <param name="renewal"></param>
        internal async Task NotifyFailure(
            RunLevel runLevel,
            Renewal renewal,
            RenewResult result,
            IEnumerable<MemoryEntry> log)
        {
            _log.Error("Renewal for {friendlyName} failed, will retry on next run", renewal.LastFriendlyName);
            var errors = result.ErrorMessages?.ToList() ?? [];
            errors.AddRange(result.OrderResults?.SelectMany(o => o.ErrorMessages ?? Enumerable.Empty<string>()) ?? []);
            if (errors.Count == 0)
            {
                errors.Add("No specific error reason provided.");
            }
            errors.ForEach(e => _log.Error("{error:l}", e));

            // Do not send emails when running interactively      
            if (runLevel.HasFlag(RunLevel.Unattended))
            {
                // Targets log while sending, so give them all the same fixed copy
                var snapshot = log.ToList();
                foreach (var target in EnabledTargets)
                {
                    try
                    {
                        await target.SendFailure(renewal, snapshot, errors);
                    }
                    catch (Exception ex)
                    {
                        _log.Error(ex, "Unable to send notification using {n}", target.Label);
                    }
                }
            }
        }

        /// <summary>
        /// Handle general program failure notification
        /// </summary>
        /// <param name="runLevel"></param>
        /// <param name="renewal"></param>
        internal async Task NotifyFailure(RunLevel runLevel, IEnumerable<MemoryEntry> log)
        {
            _log.Error("General program failure");
            if (runLevel.HasFlag(RunLevel.Unattended))
            {
                var snapshot = log.ToList();
                foreach (var target in EnabledTargets)
                {
                    try
                    {
                        await target.SendFailure(snapshot);
                    }
                    catch (Exception ex)
                    {
                        _log.Error(ex, "Unable to send notification using {n}", target.Label);
                    }
                }
            }
        }

        /// <summary>
        /// Handle failure notification
        /// </summary>
        /// <param name="runLevel"></param>
        /// <param name="renewal"></param>
        internal async Task NotifyTest()
        {
            foreach (var target in _targets)
            {
                if (target.State.Disabled)
                {
                    _log.Information("{n} disabled: {m}", target.Label, target.State.Reason);
                } 
                else
                {
                    try
                    {
                        _log.Information("Sending test notification via {n}", target.Label);
                        await target.SendTest();
                    }
                    catch (Exception ex)
                    {
                        _log.Error(ex, "Unable to send notification using {n}", target.Label);
                    }
                }
            }
        }

        internal async Task NotifyCancel(Renewal renewal) 
        {
            foreach (var target in EnabledTargets)
            {
                try
                {
                    await target.SendCancel(renewal);
                }
                catch
                {
                    _log.Error("Unable to send notification using {n}", target.Label);
                }
            }
        }
    }
}