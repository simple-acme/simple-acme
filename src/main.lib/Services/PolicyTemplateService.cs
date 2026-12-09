using PKISharp.WACS.Configuration.Settings;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;

namespace PKISharp.WACS.Services
{
    internal sealed class PolicyTemplateService(ILogService log)
    {
        public const string PolicyName = "simple-acme";
        public const string PolicyKey = @"SOFTWARE\Policies\simple-acme\simple-acme";

        private static readonly XNamespace AdmxNamespace =
            "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions";
        private static readonly XNamespace AdmlNamespace =
            "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions";

        internal void Generate(string outputDirectory = ".")
        {
            var policies = new List<PolicyProperty>();
            CollectPolicies(typeof(Settings), "Settings", policies);

            var admx = CreateAdmx(policies);
            var adml = CreateAdml(policies);
            var output = Path.GetFullPath(outputDirectory);
            Directory.CreateDirectory(output);
            var enUsDirectory = Path.Combine(output, "en-US");
            Directory.CreateDirectory(enUsDirectory);
            var admxPath = Path.Combine(output, $"{PolicyName}.admx");
            var admlPath = Path.Combine(enUsDirectory, $"{PolicyName}.adml");
            admx.Save(admxPath);
            adml.Save(admlPath);

            var zipPath = Path.Combine(output, $"{PolicyName}.admx.zip");
            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(admxPath, $"{PolicyName}.admx");
                zip.CreateEntryFromFile(
                    admlPath,
                    $"en-US/{PolicyName}.adml");
            }
            log.Debug(
                "ADMX templates written to {admx} and {zip}",
                admxPath,
                zipPath);
        }

        private static void CollectPolicies(
            Type type,
            string prefix,
            ICollection<PolicyProperty> policies)
        {
            IEnumerable<PropertyInfo> properties = [];
#if PLUGGABLE
            properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
#endif
            foreach (var property in properties)
            {
                var metadata = property.GetCustomAttribute<SettingsValueAttribute>();
                if (metadata?.Hidden ?? false)
                {
                    continue;
                }

                var path = prefix == "Settings"
                    ? property.Name
                    : $"{prefix}.{property.Name}";
                var propertyType = property.PropertyType;
                if (propertyType.IsGenericType &&
                    propertyType.GetGenericTypeDefinition() == typeof(Nullable<>))
                {
                    propertyType = Nullable.GetUnderlyingType(propertyType)!;
                }

                if (propertyType.IsInNamespace("PKISharp.WACS"))
                {
                    CollectPolicies(propertyType, path, policies);
                }
                else
                {
                    policies.Add(new PolicyProperty(path, propertyType, metadata));
                }
            }
        }

        private static XDocument CreateAdmx(IReadOnlyCollection<PolicyProperty> policies)
        {
            var root = new XElement(AdmxNamespace + "policyDefinitions",
                new XAttribute("revision", "1.0"),
                new XAttribute("schemaVersion", "1.0"),
                new XElement(AdmxNamespace + "policyNamespaces",
                    new XElement(AdmxNamespace + "target",
                        new XAttribute("prefix", "simpleacme"),
                        new XAttribute("namespace", "PKISharp.WACS.Policies.SimpleAcme")),
                    new XElement(AdmxNamespace + "using",
                        new XAttribute("prefix", "windows"),
                        new XAttribute("namespace", "Microsoft.Policies.Windows"))),
                new XElement(AdmxNamespace + "resources",
                    new XAttribute("minRequiredRevision", "1")),
                new XElement(AdmxNamespace + "supportedOn",
                    new XElement(AdmxNamespace + "definitions",
                        new XElement(AdmxNamespace + "definition",
                            new XAttribute("name", "SUPPORTED_WIN10"),
                            new XAttribute("displayName", "$(string:SUPPORTED_WIN10)")))),
                new XElement(AdmxNamespace + "categories",
                    new XElement(AdmxNamespace + "category",
                        new XAttribute("name", "SimpleAcme"),
                        new XAttribute("displayName", "$(string:SimpleAcme)"))),
                new XElement(AdmxNamespace + "policies"));

            var policyElements = root.Element(AdmxNamespace + "policies")!;
            foreach (var policy in policies)
            {
                var policyElement = new XElement(AdmxNamespace + "policy",
                    new XAttribute("name", policy.Id),
                    new XAttribute("class", "Both"),
                    new XAttribute("displayName", $"$(string:{policy.Id})"),
                    new XAttribute("explainText", $"$(string:{policy.ExplainId})"),
                    new XAttribute("presentation", $"$(presentation:{policy.Id})"),
                    new XAttribute("key", PolicyKey),
                    new XAttribute("supportedOn", "SUPPORTED_WIN10"));

                if (!policy.IsArray)
                {
                    policyElement.Add(new XAttribute("valueName", policy.Path));
                }

                var elements = new XElement(AdmxNamespace + "elements");
                AddElement(elements, policy);
                if (elements.Elements().Any())
                {
                    policyElement.Add(elements);
                }
                policyElements.Add(policyElement);
            }

            return new XDocument(
                new XDeclaration("1.0", "utf-8", "yes"),
                root);
        }

        private static void AddElement(XElement elements, PolicyProperty policy)
        {
            if (policy.IsArray)
            {
                elements.Add(new XElement(AdmxNamespace + "list",
                    new XAttribute("id", policy.Id),
                    new XAttribute("key", $"{PolicyKey}\\{policy.Path}")));
                return;
            }

            if (policy.IsBoolean)
            {
                elements.Add(new XElement(AdmxNamespace + "boolean",
                    new XAttribute("id", policy.Id),
                    new XAttribute("valueName", policy.Path),
                    new XElement(AdmxNamespace + "trueValue",
                        new XElement(AdmxNamespace + "decimal",
                            new XAttribute("value", "1"))),
                    new XElement(AdmxNamespace + "falseValue",
                        new XElement(AdmxNamespace + "decimal",
                            new XAttribute("value", "0")))));
                return;
            }

            if (policy.IsInteger)
            {
                var decimalElement = new XElement(AdmxNamespace + "decimal",
                    new XAttribute("id", policy.Id),
                    new XAttribute("valueName", policy.Path),
                    new XAttribute("required", "true"));
                elements.Add(decimalElement);
                return;
            }

            if (policy.IsEnum)
            {
                var enumElement = new XElement(AdmxNamespace + "enum",
                    new XAttribute("id", policy.Id),
                    new XAttribute("valueName", policy.Path),
                    new XAttribute("required", "true"));
                foreach (var enumValue in Enum.GetValues(policy.Type))
                {
                    var name = Enum.GetName(policy.Type, enumValue);
                    if (name == null)
                    {
                        continue;
                    }
                    enumElement.Add(new XElement(AdmxNamespace + "item",
                        new XAttribute("displayName", $"$(string:{policy.Id}_{name})"),
                        new XElement(AdmxNamespace + "value",
                            new XElement(AdmxNamespace + "string",
                                new XAttribute("value", name)))));
                }
                elements.Add(enumElement);
                return;
            }

            elements.Add(new XElement(AdmxNamespace + "text",
                new XAttribute("id", policy.Id),
                new XAttribute("valueName", policy.Path),
                new XAttribute("required", "false")));
        }

        private static XDocument CreateAdml(IReadOnlyCollection<PolicyProperty> policies)
        {
            var root = new XElement(AdmlNamespace + "policyDefinitionResources",
                new XAttribute("revision", "1.0"),
                new XAttribute("schemaVersion", "1.0"),
                new XElement(AdmlNamespace + "displayName"),
                new XElement(AdmlNamespace + "description"),
                new XElement(AdmlNamespace + "resources",
                    new XElement(AdmlNamespace + "stringTable"),
                    new XElement(AdmlNamespace + "presentationTable")));

            var resources = root.Element(AdmlNamespace + "resources")!;
            var strings = resources.Element(AdmlNamespace + "stringTable")!;
            strings.Add(
                new XElement(AdmlNamespace + "string",
                    new XAttribute("id", "SimpleAcme"),
                    "simple-acme"),
                new XElement(AdmlNamespace + "string",
                    new XAttribute("id", "SUPPORTED_WIN10"),
                    "At least Windows 10"));

            var presentations = resources.Element(AdmlNamespace + "presentationTable")!;
            foreach (var policy in policies)
            {
                strings.Add(
                    new XElement(AdmlNamespace + "string",
                        new XAttribute("id", policy.Id),
                        policy.DisplayName),
                    new XElement(AdmlNamespace + "string",
                        new XAttribute("id", policy.ExplainId),
                        policy.Explanation));

                XElement presentation;
                if (policy.IsArray)
                {
                    presentation = new XElement(AdmlNamespace + "presentation",
                        new XAttribute("id", policy.Id),
                        new XElement(AdmlNamespace + "listBox",
                            new XAttribute("refId", policy.Id)));
                }
                else if (policy.IsBoolean)
                {
                    presentation = new XElement(AdmlNamespace + "presentation",
                        new XAttribute("id", policy.Id),
                        new XElement(AdmlNamespace + "checkBox",
                            new XAttribute("refId", policy.Id),
                            policy.DisplayName));
                }
                else if (policy.IsInteger)
                {
                    presentation = new XElement(AdmlNamespace + "presentation",
                        new XAttribute("id", policy.Id),
                        new XElement(AdmlNamespace + "decimalTextBox",
                            new XAttribute("refId", policy.Id),
                            new XAttribute("defaultValue", "0"),
                            policy.DisplayName));
                }
                else if (policy.IsEnum)
                {
                    presentation = new XElement(AdmlNamespace + "presentation",
                        new XAttribute("id", policy.Id),
                        new XElement(AdmlNamespace + "dropdownList",
                            new XAttribute("refId", policy.Id),
                            new XAttribute("defaultItem", "0"),
                            policy.DisplayName));
                    foreach (var enumValue in Enum.GetValues(policy.Type))
                    {
                        var name = Enum.GetName(policy.Type, enumValue);
                        if (name != null)
                        {
                            strings.Add(new XElement(AdmlNamespace + "string",
                                new XAttribute("id", $"{policy.Id}_{name}"),
                                name));
                        }
                    }
                }
                else
                {
                    presentation = new XElement(AdmlNamespace + "presentation",
                        new XAttribute("id", policy.Id),
                        new XElement(AdmlNamespace + "textBox",
                            new XAttribute("refId", policy.Id),
                            new XElement(AdmlNamespace + "label", policy.DisplayName),
                            new XElement(AdmlNamespace + "defaultValue")));
                }
                presentations.Add(presentation);
            }

            return new XDocument(
                new XDeclaration("1.0", "utf-8", "yes"),
                root);
        }

        private sealed record PolicyProperty(
            string Path,
            Type Type,
            SettingsValueAttribute? Metadata)
        {
            public string Id => SanitizeId(Path);
            public string ExplainId => $"{Id}_Explain";
            public string DisplayName => SplitWords(Path);
            public string Explanation
            {
                get
                {
                    var text = Metadata?.Description ?? $"Configures {Path}.";
                    return text
                        .Replace("<code>", "")
                        .Replace("</code>", "")
                        .Replace("<div", " ")
                        .Replace("/div>", "")
                        .Replace("<table", " ")
                        .Replace("<tr>", " ")
                        .Replace("<th>", " ")
                        .Replace("<td>", " ")
                        .Replace("</tr>", " ")
                        .Replace("</th>", " ")
                        .Replace("</td>", " ")
                        .Replace("<a", " ")
                        .Replace(">", "")
                        .Replace("&", "&amp;");
                }
            }
            public bool IsBoolean => Type == typeof(bool);
            public bool IsInteger => Type == typeof(int) || Type == typeof(long);
            public bool IsEnum => Type.IsEnum;
            public bool IsArray =>
                Type == typeof(List<string>) ||
                Type == typeof(List<int>) ||
                Type == typeof(List<long>) ||
                Type == typeof(IEnumerable<string>) ||
                Type == typeof(string[]);
        }

        private static string SanitizeId(string input)
        {
            var builder = new StringBuilder("P_");
            foreach (var character in input)
            {
                builder.Append(char.IsLetterOrDigit(character) ? character : '_');
            }
            return builder.ToString();
        }

        private static string SplitWords(string input)
        {
            var result = input.Replace('.', ' ');
            var builder = new StringBuilder();
            for (var i = 0; i < result.Length; i++)
            {
                var character = result[i];
                if (i > 0 &&
                    char.IsUpper(character) &&
                    (char.IsLower(result[i - 1]) || char.IsDigit(result[i - 1])))
                {
                    builder.Append(' ');
                }
                builder.Append(character);
            }
            return builder.ToString();
        }
    }
}
