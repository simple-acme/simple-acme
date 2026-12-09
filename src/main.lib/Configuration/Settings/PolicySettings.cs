using Microsoft.Win32;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace PKISharp.WACS.Configuration.Settings
{
    public sealed class PolicySettings
    {
        public const string MachinePolicyPath = @"SOFTWARE\Policies\simple-acme\simple-acme";
        public const string UserPolicyPath = @"SOFTWARE\Policies\simple-acme\simple-acme";

        public Settings? Machine { get; private set; }
        public Settings? User { get; private set; }

        public static PolicySettings Load()
        {
            var ret = new PolicySettings();
            if (OperatingSystem.IsWindows())
            {
                ret.Machine = Load(Registry.LocalMachine, MachinePolicyPath);
                ret.User = Load(Registry.CurrentUser, UserPolicyPath);
            }
            return ret;
        }

        public static Settings? Load(RegistryKey hive, string path)
        {
            using var key = hive.OpenSubKey(path, false);
            return key == null ? null : Load(key);
        }

        public static Settings? Load(RegistryKey key)
        {
            var ret = new Settings();
            var found = false;
            foreach (var value in EnumerateValues(key))
            {
                if (ApplyValue(ret, value.Key, value.Value))
                {
                    found = true;
                }
            }
            return found ? Settings.Modernize(ret) : null;
        }

        public static bool ApplyValue(Settings settings, string path, object? value)
        {
            if (string.IsNullOrWhiteSpace(path) || value == null)
            {
                return false;
            }

            var parts = path.Replace('\\', '.').Replace('/', '.').Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return false;
            }

            object current = settings;
            var currentType = typeof(Settings);

            for (var i = 0; i < parts.Length - 1; i++)
            {
                var property = FindProperty(currentType, parts[i]);
                if (property == null)
                {
                    return false;
                }

                var nestedType = property.PropertyType;
                if (nestedType.IsGenericType && nestedType.GetGenericTypeDefinition() == typeof(Nullable<>))
                {
                    nestedType = Nullable.GetUnderlyingType(nestedType)!;
                }
                if (!nestedType.IsClass || nestedType == typeof(string) || nestedType == typeof(Uri))
                {
                    return false;
                }

                var nested = property.GetValue(current);
                if (nested == null)
                {
                    nested = Activator.CreateInstance(nestedType);
                    if (nested == null)
                    {
                        return false;
                    }
                    property.SetValue(current, nested);
                }
                current = nested;
                currentType = nestedType;
            }

            var leaf = FindProperty(currentType, parts[^1]);
            if (leaf == null || !leaf.CanWrite)
            {
                return false;
            }

            var converted = ConvertValue(value, leaf.PropertyType);
            if (converted == null)
            {
                return false;
            }
            leaf.SetValue(current, converted);
            return true;
        }

        private static PropertyInfo? FindProperty(Type type, string name)
        {
            return type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        }

        private static object? ConvertValue(object value, Type targetType)
        {
            if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(Nullable<>))
            {
                targetType = Nullable.GetUnderlyingType(targetType)!;
            }

            var text = value is string[] strings
                ? string.Join(",", strings)
                : value.ToString() ?? "";

            try
            {
                if (targetType == typeof(string))
                {
                    return text;
                }
                if (targetType == typeof(bool))
                {
                    if (value is int intValue)
                    {
                        return intValue != 0;
                    }
                    return bool.Parse(text);
                }
                if (targetType == typeof(int))
                {
                    return Convert.ToInt32(value);
                }
                if (targetType == typeof(long))
                {
                    return Convert.ToInt64(value);
                }
                if (targetType == typeof(Uri))
                {
                    return Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null;
                }
                if (targetType == typeof(TimeSpan))
                {
                    return TimeSpan.TryParse(text, out var time) ? time : null;
                }
                if (targetType.IsEnum)
                {
                    return Enum.Parse(targetType, text, true);
                }
                if (targetType == typeof(List<string>) || targetType == typeof(IEnumerable<string>) ||
                    targetType == typeof(string[]) )
                {
                    var items = value is string[] multi ? multi :
                        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (targetType == typeof(List<string>) || targetType == typeof(IEnumerable<string>))
                    {
                        return items.ToList();
                    }
                    return items;
                }
                if (targetType == typeof(List<int>) || targetType == typeof(List<long>))
                {
                    var items = value is string[] multi ? multi : text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (targetType == typeof(List<int>))
                    {
                        return items.Select(int.Parse).ToList();
                    }
                    return items.Select(long.Parse).ToList();
                }
                if (targetType.IsClass)
                {
                    return JsonSerializer.Deserialize(text, targetType);
                }
            }
            catch
            {
                return null;
            }
            return null;
        }

        private static IEnumerable<KeyValuePair<string, object?>> EnumerateValues(
            RegistryKey key,
            string prefix = "")
        {
            foreach (var valueName in key.GetValueNames())
            {
                var name = string.IsNullOrWhiteSpace(valueName) ? null : valueName;
                if (name != null)
                {
                    var path = string.IsNullOrEmpty(prefix) ? name : $"{prefix}.{name}";
                    yield return new KeyValuePair<string, object?>(
                        path,
                        key.GetValue(name, null, RegistryValueOptions.None));
                }
            }

            foreach (var subKeyName in key.GetSubKeyNames())
            {
                using var subKey = key.OpenSubKey(subKeyName, false);
                if (subKey == null)
                {
                    continue;
                }
                var subKeyPath = string.IsNullOrEmpty(prefix)
                    ? subKeyName
                    : $"{prefix}.{subKeyName}";
                var subKeyValues = subKey.GetValueNames()
                    .Select(name => subKey.GetValue(name)?.ToString())
                    .Where(value => value != null)
                    .Select(value => value!)
                    .ToArray();
                if (subKeyValues.Length > 0)
                {
                    yield return new KeyValuePair<string, object?>(
                        subKeyPath,
                        subKeyValues);
                }
                foreach (var value in EnumerateValues(subKey, subKeyPath))
                {
                    yield return value;
                }
            }
        }
    }
}
