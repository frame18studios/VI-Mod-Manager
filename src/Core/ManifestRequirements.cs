using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// A declared dependency read from a manifest. It is inert metadata: the manager never installs,
/// downloads or executes anything it names.
/// </summary>
public sealed class PackageRequirement
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "mod";
    public string Constraint { get; set; } = "";
    public string MinVersion { get; set; } = "";
    public string MaxVersion { get; set; } = "";
    public string ExactVersion { get; set; } = "";
    public bool Optional { get; set; }

    /// <summary>Optional https link the author declared for this requirement.</summary>
    public string SourceUrl { get; set; } = "";

    /// <summary>Optional lowercase SHA-256 declared for the download.</summary>
    public string Sha256 { get; set; } = "";
}

/// <summary>
/// Reads optional <c>requires</c>, <c>requirements</c>, <c>dependencies</c>, manager-version and
/// game-version declarations. Warnings are advisory: a package can still be deployed when a
/// declaration is unmet, but the user sees the reason before writing anything.
/// </summary>
public static class ManifestRequirements
{
    private static readonly string[] DependencyKeys = { "requires", "requirements", "dependencies" };
    private static readonly string[] ManagerMinKeys =
        { "min_manager_version", "minimumManagerVersion", "manager_min", "manager_version" };
    private static readonly string[] ManagerMaxKeys =
        { "max_manager_version", "maximumManagerVersion", "manager_max" };
    private static readonly string[] GameKeys =
        { "game_version", "gameVersion", "target_game_version", "supported_game_version" };

    private static readonly Regex VersionTextPattern = new(
        @"^(?<name>.+?)\s*(?:(?<op>>=|<=|==|=|>|<|\^|~)\s*(?<version>[0-9][^\s,;]*)|(?<version>[0-9][^\s,;]*?)(?<plus>\+)?)$",
        RegexOptions.Compiled);

    public static List<PackageRequirement> Parse(JsonObject? manifest)
    {
        var result = new List<PackageRequirement>();
        if (manifest is null)
        {
            return result;
        }

        foreach (string key in DependencyKeys)
        {
            if (manifest[key] is JsonArray array)
            {
                foreach (JsonNode? node in array)
                {
                    Add(result, ParseNode(node, null));
                }
            }
            else if (manifest[key] is JsonObject map)
            {
                foreach (var pair in map)
                {
                    Add(result, ParseNode(pair.Value, pair.Key));
                }
            }
        }

        AddVersionDeclaration(result, manifest, ManagerMinKeys, "manager", "minimum");
        AddVersionDeclaration(result, manifest, ManagerMaxKeys, "manager", "maximum");
        AddVersionDeclaration(result, manifest, GameKeys, "game", "declaration");

        return result;
    }

    /// <summary>Advisory warnings for the current library; no warning blocks a deployment.</summary>
    public static IReadOnlyList<string> Warnings(
        JsonObject? manifest,
        ModRecord mod,
        IReadOnlyList<ModRecord> library)
    {
        var warnings = new List<string>();
        if (manifest is null)
        {
            return warnings;
        }

        foreach (PackageRequirement requirement in Parse(manifest))
        {
            if (string.Equals(requirement.Kind, "manager", StringComparison.OrdinalIgnoreCase))
            {
                string? problem = CheckManager(requirement, AppInfo.Version);
                if (problem is not null)
                {
                    warnings.Add(problem);
                }

                continue;
            }

            if (string.Equals(requirement.Kind, "game", StringComparison.OrdinalIgnoreCase))
            {
                string label = string.IsNullOrWhiteSpace(requirement.Constraint)
                    ? "unspecified"
                    : requirement.Constraint;
                warnings.Add($"Declares game version {label}; this mod manager does not verify game versions.");
                continue;
            }

            if (requirement.Name.Length == 0
                || string.Equals(requirement.Name, mod.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(requirement.Name, mod.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ModRecord? match = library.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, requirement.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.Name, requirement.Name, StringComparison.OrdinalIgnoreCase));
            string stated = ConstraintLabel(requirement);

            if (match is null)
            {
                if (!requirement.Optional)
                {
                    warnings.Add($"Requires '{requirement.Name}'{stated}; it is not in this library.");
                }

                continue;
            }

            if (!match.Enabled)
            {
                if (!requirement.Optional)
                {
                    warnings.Add($"Requires '{requirement.Name}'{stated}; it is disabled.");
                }

                continue;
            }

            if (!match.Installed)
            {
                if (!requirement.Optional)
                {
                    warnings.Add($"Requires '{requirement.Name}'{stated}; it is in the library but not deployed.");
                }

                continue;
            }

            bool? satisfies = Satisfies(match.Version, requirement);
            if (satisfies is false)
            {
                warnings.Add($"Requires '{requirement.Name}'{stated}; the deployed version is {match.Version}.");
            }
            else if (satisfies is null && HasConstraint(requirement))
            {
                warnings.Add($"Requires '{requirement.Name}'{stated}; its version cannot be compared, so this was not verified.");
            }
        }

        return warnings;
    }

    /// <summary>True when the requirement's version constraint could be evaluated.</summary>
    public static bool? Satisfies(string? version, PackageRequirement requirement)
    {
        if (!HasConstraint(requirement))
        {
            return true;
        }

        Version? actual = ParseVersion(version);
        if (actual is null)
        {
            return null;
        }

        if (requirement.MinVersion.Length > 0)
        {
            Version? minimum = ParseVersion(requirement.MinVersion);
            if (minimum is null || actual.CompareTo(minimum) < 0)
            {
                return minimum is null ? null : false;
            }
        }

        if (requirement.MaxVersion.Length > 0)
        {
            Version? maximum = ParseVersion(requirement.MaxVersion);
            if (maximum is null || actual.CompareTo(maximum) > 0)
            {
                return maximum is null ? null : false;
            }
        }

        if (requirement.ExactVersion.Length > 0)
        {
            Version? exact = ParseVersion(requirement.ExactVersion);
            if (exact is null || actual.CompareTo(exact) != 0)
            {
                return exact is null ? null : false;
            }
        }

        return true;
    }

    private static void Add(List<PackageRequirement> result, PackageRequirement? requirement)
    {
        if (requirement is null || requirement.Name.Length == 0)
        {
            return;
        }

        bool duplicate = result.Any(existing =>
            string.Equals(existing.Kind, requirement.Kind, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.Name, requirement.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.Constraint, requirement.Constraint, StringComparison.OrdinalIgnoreCase));
        if (!duplicate)
        {
            result.Add(requirement);
        }
    }

    private static PackageRequirement? ParseNode(JsonNode? node, string? fallbackName)
    {
        if (node is JsonValue value)
        {
            return ParseText(Text(value) ?? "", fallbackName);
        }

        if (node is not JsonObject obj)
        {
            return null;
        }

        string name = Text(obj["id"]) ?? Text(obj["name"]) ?? Text(obj["title"]) ?? fallbackName ?? "";
        string version = Text(obj["version"]) ?? Text(obj["constraint"]) ?? "";
        string min = Text(obj["minVersion"]) ?? Text(obj["min_version"]) ?? Text(obj["min"]) ?? "";
        string max = Text(obj["maxVersion"]) ?? Text(obj["max_version"]) ?? Text(obj["max"]) ?? "";
        string exact = Text(obj["exactVersion"]) ?? Text(obj["exact"]) ?? "";
        bool optional = IsTrue(obj["optional"]) || IsTrue(obj["recommended"]) || IsFalse(obj["required"]);

        string url = Text(obj["url"]) ?? Text(obj["source"]) ?? Text(obj["source_url"])
            ?? Text(obj["download"]) ?? Text(obj["download_url"]) ?? "";
        url = url.Trim();
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "";
        }

        string sha = (Text(obj["sha256"]) ?? Text(obj["hash"]) ?? Text(obj["checksum"]) ?? "")
            .Trim()
            .ToLowerInvariant();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit))
        {
            sha = "";
        }

        if (version.Length > 0 && min.Length == 0 && max.Length == 0 && exact.Length == 0)
        {
            (min, max, exact) = DecodeVersion(version);
        }

        string kind = Classify(name, obj);
        name = StripVersion(name);
        if (name.Length == 0)
        {
            return null;
        }

        return new PackageRequirement
        {
            Name = name.Trim(),
            Kind = kind,
            Constraint = Constraint(min, max, exact, version),
            MinVersion = min,
            MaxVersion = max,
            ExactVersion = exact,
            Optional = optional,
            SourceUrl = url,
            Sha256 = sha,
        };
    }

    private static PackageRequirement ParseText(string text, string? fallbackName)
    {
        string clean = text.Trim();
        string name = clean;
        string version = "";
        bool constraintOnly = clean.Length > 0
            && (char.IsDigit(clean[0]) || clean[0] is '>' or '<' or '=' or '^' or '~' || clean.EndsWith("+", StringComparison.Ordinal));
        if (fallbackName is not null && constraintOnly)
        {
            // A mapping such as { "Foo": ">= 1.2" } keeps the name in the key.
            name = fallbackName.Trim();
            version = clean;
        }
        else
        {
            Match match = VersionTextPattern.Match(clean);
            if (match.Success)
            {
                name = match.Groups["name"].Value.Trim();
                string op = match.Groups["op"].Value;
                string raw = match.Groups["version"].Value;
                version = (op.Length > 0 ? op : match.Groups["plus"].Success ? "+" : "") + raw;
            }
        }

        string kind = Classify(name, null);
        if (fallbackName is not null && !string.Equals(kind, "mod", StringComparison.OrdinalIgnoreCase))
        {
            kind = Classify(fallbackName, null);
        }

        var (min, max, exact) = DecodeVersion(version);
        return new PackageRequirement
        {
            Name = name,
            Kind = kind,
            Constraint = Constraint(min, max, exact, clean == name ? "" : clean),
            MinVersion = min,
            MaxVersion = max,
            ExactVersion = exact,
        };
    }

    private static string Classify(string name, JsonObject? obj)
    {
        string kind = Text(obj?["kind"]) ?? "";
        if (kind.Length > 0)
        {
            return kind.ToLowerInvariant();
        }

        string lower = name.ToLowerInvariant();
        if (lower.Contains("manager", StringComparison.Ordinal))
        {
            return "manager";
        }

        if (lower is "game" or "game_version" or "game version" || lower.Contains("game version", StringComparison.Ordinal))
        {
            return "game";
        }

        return "mod";
    }

    private static void AddVersionDeclaration(
        List<PackageRequirement> result,
        JsonObject manifest,
        string[] keys,
        string kind,
        string constraintKind)
    {
        foreach (string key in keys)
        {
            JsonNode? node = manifest[key];
            if (node is null)
            {
                continue;
            }

            string min = "";
            string max = "";
            string exact = "";
            string label = "";
            if (node is JsonObject obj)
            {
                min = Text(obj["min"]) ?? Text(obj["minVersion"]) ?? Text(obj["min_version"]) ?? "";
                max = Text(obj["max"]) ?? Text(obj["maxVersion"]) ?? Text(obj["max_version"]) ?? "";
                exact = Text(obj["exact"]) ?? Text(obj["exactVersion"]) ?? "";
                label = string.IsNullOrWhiteSpace(min) ? Text(obj["version"]) ?? "" : min;
            }
            else
            {
                label = Text(node) ?? "";
                (min, max, exact) = DecodeVersion(label);
            }

            if (label.Length == 0 && max.Length == 0)
            {
                continue;
            }

            Add(result, new PackageRequirement
            {
                Name = kind == "manager" ? "VI Mod Manager" : "Game version",
                Kind = kind,
                Constraint = Constraint(min, max, exact, label),
                MinVersion = constraintKind == "minimum" ? min : "",
                MaxVersion = constraintKind == "maximum" ? max : "",
                ExactVersion = exact,
            });
            return;
        }
    }

    private static (string Min, string Max, string Exact) DecodeVersion(string raw)
    {
        string text = raw.Trim();
        if (text.Length == 0)
        {
            return ("", "", "");
        }

        if (text.StartsWith(">=", StringComparison.Ordinal) || text.StartsWith("^", StringComparison.Ordinal))
        {
            int skip = text.StartsWith(">=", StringComparison.Ordinal) ? 2 : 1;
            return (text[skip..].Trim(), "", "");
        }

        if (text.StartsWith("<=", StringComparison.Ordinal))
        {
            return ("", text[2..].Trim(), "");
        }

        if (text.StartsWith("==", StringComparison.Ordinal) || text.StartsWith("=", StringComparison.Ordinal)
            || text.StartsWith("~", StringComparison.Ordinal))
        {
            int skip = text.StartsWith("==", StringComparison.Ordinal) ? 2 : 1;
            return ("", "", text[skip..].Trim());
        }

        if (text.StartsWith(">", StringComparison.Ordinal))
        {
            return (text[1..].Trim(), "", "");
        }

        if (text.StartsWith("<", StringComparison.Ordinal))
        {
            return ("", text[1..].Trim(), "");
        }

        if (text.EndsWith("+", StringComparison.Ordinal))
        {
            return (text[..^1].Trim(), "", "");
        }

        return (text, "", "");
    }

    private static string Constraint(string min, string max, string exact, string fallback)
    {
        if (min.Length > 0 && max.Length > 0)
        {
            return $">= {min}, <= {max}";
        }

        if (min.Length > 0)
        {
            return $">= {min}";
        }

        if (max.Length > 0)
        {
            return $"<= {max}";
        }

        if (exact.Length > 0)
        {
            return $"= {exact}";
        }

        return fallback.Trim();
    }

    private static string ConstraintLabel(PackageRequirement requirement) =>
        requirement.Constraint.Length == 0 ? "" : " " + requirement.Constraint;

    private static bool HasConstraint(PackageRequirement requirement) =>
        requirement.MinVersion.Length > 0 || requirement.MaxVersion.Length > 0 || requirement.ExactVersion.Length > 0;

    private static string? CheckManager(PackageRequirement requirement, string current)
    {
        if (!HasConstraint(requirement))
        {
            return null;
        }

        bool? ok = Satisfies(current, requirement);
        if (ok is null)
        {
            return $"Declares {ConstraintLabel(requirement).Trim()} for VI Mod Manager; the constraint could not be compared.";
        }

        return ok.Value
            ? null
            : $"Needs VI Mod Manager{ConstraintLabel(requirement)}; this build is {current}.";
    }

    private static string StripVersion(string name)
    {
        Match match = VersionTextPattern.Match(name.Trim());
        return match.Success ? match.Groups["name"].Value.Trim() : name.Trim();
    }

    private static Version? ParseVersion(string? raw)
    {
        string text = (raw ?? "").Trim();
        if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            text = text[1..];
        }

        int cut = text.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0)
        {
            text = text[..cut];
        }

        string[] parts = text.Split('.');
        if (parts.Length == 0 || parts.Length > 4)
        {
            return null;
        }

        var numbers = new int[4];
        for (int index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], out numbers[index]) || numbers[index] < 0)
            {
                return null;
            }
        }

        return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
    }

    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value => value.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => value.GetValue<string>(),
            System.Text.Json.JsonValueKind.Number => value.ToJsonString(),
            System.Text.Json.JsonValueKind.True => "true",
            System.Text.Json.JsonValueKind.False => "false",
            _ => null,
        },
        _ => null,
    };

    private static bool IsTrue(JsonNode? node) =>
        string.Equals(Text(node), "true", StringComparison.OrdinalIgnoreCase);

    private static bool IsFalse(JsonNode? node) =>
        string.Equals(Text(node), "false", StringComparison.OrdinalIgnoreCase);
}
