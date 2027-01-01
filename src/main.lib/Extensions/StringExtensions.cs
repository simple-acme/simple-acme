using PKISharp.WACS.Services;
using PKISharp.WACS.Services.Serialization;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PKISharp.WACS.Extensions
{
    public static partial class StringExtensions
    {
        /// <summary>
        /// Convert URI to a string which can be used as a directory name
        /// </summary>
        /// <param name="uri"></param>
        /// <returns></returns>
        [return: NotNullIfNotNull(nameof(uri))]
        public static string? CleanUri(this Uri? uri)
        {
            if (uri == null)
            {
                return null;
            }
            var str = uri.ToString();
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                str = str.Replace($"{uri.UserInfo}@", "");
            }
            str = str.Replace("https://", "").Replace("http://", "");
            return str.CleanPath();
        }

        /// <summary>
        /// Remove Path.GetInvalidFileNameChars from a string
        /// </summary>
        /// <param name="fileName"></param>
        /// <returns></returns>
        [return: NotNullIfNotNull(nameof(fileName))]
        public static string? CleanPath(this string? fileName)
        {
            if (fileName == null)
            {
                return null;
            }
            // Useful for handling of wildcard certificates
            fileName = fileName.Replace("*", "_");
            fileName = Path.GetInvalidFileNameChars().Aggregate(fileName, (current, c) => current.Replace(c.ToString(), string.Empty));
            if (fileName.Length == 0 || fileName.All(c => c == '.'))
            {
                throw new InvalidOperationException($"Unable to derive a valid file name");
            }
            return fileName;
        }

        /// <summary>
        /// Convert newlines to spaces
        /// </summary>
        /// <param name="input"></param>
        /// <returns></returns>
        public static string ReplaceNewLines(this string input) => NewLinesRegex().Replace(input, " ");

        /// <summary>
        /// Convert punycode (https://en.wikipedia.org/wiki/Punycode) to regular string
        /// </summary>
        /// <param name="input"></param>
        /// <returns></returns>
        public static string ConvertPunycode(this string input)
        {
            if (!string.IsNullOrEmpty(input) && (input.StartsWith("xn--") || input.Contains(".xn--")))
            {
                return new IdnMapping().GetUnicode(input);
            }
            else
            {
                return input;
            }
        }

        /// <summary>
        /// Convert CSV to a list of distinct, non-empty, lowercase parts
        /// </summary>
        /// <param name="input"></param>
        /// <returns></returns>
        public static List<string>? ParseCsv(this string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return null;
            }
            return [.. input.
                Split(',').
                Where(x => !string.IsNullOrWhiteSpace(x)).
                Select(x => x.Trim().ToLowerInvariant()).
                Distinct()];
        }

        /// <summary>
        /// Test if string represents a valid file path
        /// </summary>
        /// <param name="input"></param>
        /// <param name="logService"></param>
        /// <returns></returns>
        public static bool ValidFile([NotNullWhen(true)] this string? input, ILogService logService) =>
            input.ValidFile(logService, out _);

        /// <summary>
        /// Test if string represents a valid file path, and get the 
        /// path that was tested, i.e. with environment variables expanded. 
        /// That's the one to use for accessing the file.
        /// </summary>
        /// <param name="input"></param>
        /// <param name="logService"></param>
        /// <param name="expanded"></param>
        /// <returns></returns>
        public static bool ValidFile([NotNullWhen(true)] this string? input, ILogService logService, [NotNullWhen(true)] out string? expanded)
        {
            expanded = null;
            if (string.IsNullOrWhiteSpace(input))
            {
                logService.Error("No path specified");
                return false;
            }
            try
            {
                var path = Environment.ExpandEnvironmentVariables(input);
                var fi = new FileInfo(path);
                if (!fi.Exists)
                {
                    logService.Error("File {path} does not exist", fi.FullName);
                    return false;
                }
                expanded = path;
                return true;
            }
            catch
            {
                logService.Error("Unable to parse path {path}", input);
                return false;
            }
        }

        /// <summary>
        /// Test if string represents a valid directory path
        /// </summary>
        /// <param name="input"></param>
        /// <param name="logService"></param>
        /// <returns></returns>
        public static bool ValidPath(this string? input, ILogService logService) => 
            input.ValidPath(logService, out _);

        /// <summary>
        /// Test if string represents a valid directory path, and get the 
        /// path that was tested, i.e. with environment variables expanded. 
        /// That's the one to use for accessing the directory.
        /// </summary>
        /// <param name="input"></param>
        /// <param name="logService"></param>
        /// <param name="expanded"></param>
        /// <returns></returns>
        public static bool ValidPath(this string? input, ILogService logService, [NotNullWhen(true)] out string? expanded)
        {
            expanded = null;
            if (string.IsNullOrWhiteSpace(input))
            {
                logService.Error("No path specified");
                return false;
            }
            try
            {
                var path = Environment.ExpandEnvironmentVariables(input);
                var di = new DirectoryInfo(path);
                if (!di.Exists)
                {
                    logService.Error("Directory {path} does not exist", di.FullName);
                    return false;
                }
                expanded = path;
                return true;
            }
            catch
            {
                logService.Error("Unable to parse path {path}", input);
                return false;
            }
        }

        /// <summary>
        /// Convert input pattern to regular expression
        /// </summary>
        /// <param name="pattern"></param>
        /// <returns></returns>
        public static string PatternToRegex(this string pattern)
        {
            pattern = pattern.Replace("\\\\", SlashEscape);
            pattern = pattern.Replace("\\,", CommaEscape);
            pattern = pattern.Replace("\\*", StarEscape);
            pattern = pattern.Replace("\\?", QuestionEscape);
            var parts = pattern.ParseCsv()!;
            return $"^({string.Join('|', parts.Select(x => Regex.Escape(x).PatternToRegexPart()))})$";
        }

        private const string SlashEscape = "~slash~";
        private const string CommaEscape = "~comma~";
        private const string StarEscape = "~star~";
        private const string QuestionEscape = "~question~";

        public static string EscapePattern(this string pattern)
        {
            return pattern.
               Replace("\\", "\\\\").
               Replace(",", "\\,").
               Replace("*", "\\*").
               Replace("?", "\\?");
        }

        private static string PatternToRegexPart(this string pattern)
        {
            return pattern.
                Replace("\\*", ".*").
                Replace("\\?", ".").
                Replace(SlashEscape, "\\\\").
                Replace(CommaEscape, ",").
                Replace(StarEscape, "\\*").
                Replace(QuestionEscape, "\\?");
        }

        /// <summary>
        /// Compute SHA1 hash over string
        /// </summary>
        /// <param name="original"></param>
        /// <returns></returns>
        public static string SHA1(this string original)
        {
            var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(original));
            return string.Concat(hash.Select(b => b.ToString("x2")));
        }

        [GeneratedRegex(@"\r\n?|\n")]
        private static partial Regex NewLinesRegex();
    }
}