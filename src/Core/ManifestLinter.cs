using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>A read-only issue found before a manifest is packaged or deployed.</summary>
public sealed record LintIssue(string Severity, string Field, string Message);

/// <summary>
/// Checks the parts of a manifest that can be wrong before packaging: identity, typed setting
/// bounds and defaults, dependency declarations, path collisions and conditional file groups.
/// It never modifies the manifest or reads anything outside the supplied document.
/// </summary>
public static class ManifestLinter
{
    public static IReadOnlyList<LintIssue> Lint(JsonObject manifest)
    {
        var issues = new List<LintIssue>();
        if (string.IsNullOrWhiteSpace(Text(manifest["id"])))
        {
            issues.Add(new LintIssue("warning", "id", "No stable id: one will be derived from the name."));
        }

        if (string.IsNullOrWhiteSpace(Text(manifest["name"])))
        {
            issues.Add(new LintIssue("error", "name", "The package needs a name."));
        }

        LintSettings(manifest, issues);
        LintRequirements(manifest, issues);
        LintFiles(manifest, issues);
        LintGroups(manifest, issues);
        return issues;
    }

    public static bool HasErrors(IEnumerable<LintIssue> issues) =>
        issues.Any(issue => issue.Severity == "error");

    private static void LintSettings(JsonObject manifest, List<LintIssue> issues)
    {
        string[] keys = { "settings", "variables" };
        string schemaKey = keys.FirstOrDefault(key => manifest[key] is not null) ?? "settings";
        var fields = ModConfig.ParseSchema(manifest[schemaKey]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            if (manifest[key] is not JsonArray array)
            {
                continue;
            }

            foreach (JsonNode? node in array)
            {
                if (node is not JsonObject field)
                {
                    issues.Add(new LintIssue("error", key, "Each setting must be an object."));
                    continue;
                }

                string fieldKey = Text(field["key"] ?? field["name"]);
                if (fieldKey.Length == 0)
                {
                    issues.Add(new LintIssue("error", key, "A setting has no key."));
                    continue;
                }

                if (!seen.Add(fieldKey))
                {
                    issues.Add(new LintIssue("error", key, $"Duplicate setting key: {fieldKey}"));
                }

                string type = NormalizeType(Text(field["type"]));
                if (type == "choice" && !(field["options"] is JsonArray options && options.Count > 0))
                {
                    issues.Add(new LintIssue("error", key, $"{fieldKey}: a choice needs at least one option."));
                }

                double? min = Number(field["min"]);
                double? max = Number(field["max"]);
                if (min is double low && max is double high && low > high)
                {
                    issues.Add(new LintIssue("error", key, $"{fieldKey}: min ({low}) is greater than max ({high})."));
                }

                double? step = Number(field["step"]);
                if (step is double size && (!double.IsFinite(size) || size <= 0))
                {
                    issues.Add(new LintIssue("warning", key, $"{fieldKey}: step must be positive; it will be ignored."));
                }

                ConfigField? parsed = fields.FirstOrDefault(candidate => candidate.Key == fieldKey);
                if (parsed is not null && field["default"] is JsonNode defaultValue)
                {
                    string raw = Raw(defaultValue);
                    string coerced = ModConfig.Coerce(parsed, raw);
                    if (!string.Equals(raw, coerced, StringComparison.Ordinal)
                        && !(parsed.Type is "int" or "float" && Approximately(raw, coerced)))
                    {
                        issues.Add(new LintIssue("warning", key,
                            $"{fieldKey}: default '{raw}' will be read as '{coerced}' (bounds or allowed options applied)."));
                    }
                }
            }
        }
    }

    private static void LintRequirements(JsonObject manifest, List<LintIssue> issues)
    {
        int declared = 0;
        foreach (string key in new[] { "requires", "requirements", "dependencies" })
        {
            if (manifest[key] is JsonArray array)
            {
                declared += array.Count;
            }
            else if (manifest[key] is JsonObject map)
            {
                declared += map.Count;
            }
        }

        if (declared > 0 && ManifestRequirements.Parse(manifest).Count == 0)
        {
            issues.Add(new LintIssue("warning", "requires",
                "Dependency declarations were found but none could be read; use 'Name >= 1.0' or { id, version }."));
        }
    }

    private static void LintFiles(JsonObject manifest, List<LintIssue> issues)
    {
        try
        {
            _ = Packages.Files(manifest);
        }
        catch (PackageException exception)
        {
            issues.Add(new LintIssue("error", "files", exception.Message));
        }

        string? config = ModConfig.ConfigDestination(manifest);
        if (config is not null)
        {
            try
            {
                _ = Paths.SafeRelative(config);
            }
            catch (PackageException exception)
            {
                issues.Add(new LintIssue("error", "config.file", exception.Message));
            }
        }
    }

    private static void LintGroups(JsonObject manifest, List<LintIssue> issues)
    {
        if (manifest["file_groups"] is not JsonArray)
        {
            return;
        }

        try
        {
            foreach (string issue in ConditionalFiles.Validate(manifest))
            {
                issues.Add(new LintIssue("error", "file_groups", issue));
            }
        }
        catch (PackageException exception)
        {
            issues.Add(new LintIssue("error", "file_groups", exception.Message));
        }
    }

    private static string NormalizeType(string? raw)
    {
        string type = (raw ?? "text").Trim().ToLowerInvariant();
        return type switch
        {
            "boolean" or "checkbox" or "switch" => "bool",
            "integer" => "int",
            "number" or "decimal" or "slider" => "float",
            "select" or "enum" => "choice",
            "string" => "text",
            _ => type is "bool" or "int" or "float" or "choice" or "text" ? type : "text",
        };
    }

    private static double? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number
        && double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
        && double.IsFinite(number)
            ? number
            : null;

    private static string Text(JsonNode? node) => node is JsonValue value
        && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>() ?? ""
            : "";

    private static string Raw(JsonNode node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>() ?? "",
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.ToJsonString(),
        }
        : "";

    private static bool Approximately(string raw, string coerced) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double left)
        && double.TryParse(coerced, NumberStyles.Float, CultureInfo.InvariantCulture, out double right)
        && Math.Abs(left - right) < 0.0000001;
}
