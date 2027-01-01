using Serilog.Core;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PKISharp.WACS.Services
{
    /// <summary>
    /// Logged values may originate from the ACME server (or other external sources),
    /// so they should not be able to control the terminal or to imitate log entries.
    /// </summary>
    internal partial class LogSanitizer : ILogEventEnricher
    {
        /// <summary>
        /// Prefix for all but the first line of values that span multiple lines
        /// </summary>
        internal static readonly string Continuation = $"{Environment.NewLine}  | ";

        /// <summary>
        /// Clean all values that are part of the log event
        /// </summary>
        /// <param name="logEvent"></param>
        /// <param name="propertyFactory"></param>
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
        {
            foreach (var (name, value) in logEvent.Properties.ToList())
            {
                var clean = Clean(value);
                if (!ReferenceEquals(clean, value))
                {
                    logEvent.AddOrUpdateProperty(new LogEventProperty(name, clean));
                }
            }
        }

        private static LogEventPropertyValue Clean(LogEventPropertyValue value)
        {
            switch (value)
            {
                case ScalarValue { Value: string or char or Uri } scalar:
                    var original = scalar.Value.ToString() ?? "";
                    var clean = Value(original);
                    return clean == original ? value : new ScalarValue(clean);
                case SequenceValue sequence:
                    return new SequenceValue(sequence.Elements.Select(Clean));
                case StructureValue structure:
                    return new StructureValue(structure.Properties.Select(x => new LogEventProperty(x.Name, Clean(x.Value))), structure.TypeTag);
                case DictionaryValue dictionary:
                    return new DictionaryValue(dictionary.Elements.Select(x => new KeyValuePair<ScalarValue, LogEventPropertyValue>((ScalarValue)Clean(x.Key), Clean(x.Value))));
                default:
                    return value;
            }
        }

        /// <summary>
        /// Clean a single value. New lines are preserved for readability, 
        /// but always recognizable as part of the value.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        internal static string Value(string value) => 
            NewLineRegex().IsMatch(value) ? 
                Text(NewLineRegex().Replace(value.TrimEnd('\r', '\n'), Continuation)) : 
                Text(value);

        /// <summary>
        /// Remove control characters from text composed by ourselves, 
        /// where new lines are intentional
        /// </summary>
        /// <param name="text"></param>
        /// <param name="allowed">Terminal codes that we use ourselves</param>
        /// <returns></returns>
        internal static string Text(string text, params string[] allowed) => 
            ControlRegex().Replace(text, m => 
                allowed.Any(x => string.CompareOrdinal(text, m.Index, x, 0, x.Length) == 0) ? 
                    m.Value : 
                    "?");

        /// <summary>
        /// Clean exceptions, if needed
        /// </summary>
        /// <param name="ex"></param>
        /// <returns></returns>
        internal static Exception? Wrap(Exception? ex)
        {
            if (ex == null)
            {
                return null;
            }
            var original = ex.ToString();
            var clean = original;
            foreach (var message in Messages(ex).Where(x => NewLineRegex().IsMatch(x)).Distinct())
            {
                clean = clean.Replace(message, Value(message));
            }
            clean = Text(clean);
            return clean == original ? ex : new SanitizedException(Value(ex.Message), clean);
        }

        private static IEnumerable<string> Messages(Exception ex)
        {
            yield return ex.Message;
            var inner = ex is AggregateException aggregate ? 
                aggregate.InnerExceptions : 
                ex.InnerException != null ? [ex.InnerException] : Enumerable.Empty<Exception>();
            foreach (var message in inner.SelectMany(Messages))
            {
                yield return message;
            }
        }

        /// <summary>
        /// Stand-in for the original exception, only meant to be printed
        /// </summary>
        private sealed class SanitizedException(string message, string text) : Exception(message)
        {
            public override string ToString() => text;
        }

        [GeneratedRegex(@"\r\n|\r|\n")]
        private static partial Regex NewLineRegex();

        /// <summary>
        /// Control characters, exotic line separators and codes that change the 
        /// direction of the text. Regular line breaks and tabs are allowed.
        /// </summary>
        [GeneratedRegex(@"[\p{Cc}\p{Zl}\p{Zp}\u202A-\u202E\u2066-\u2069-[\r\n\t]]|\r(?!\n)")]
        private static partial Regex ControlRegex();
    }
}
