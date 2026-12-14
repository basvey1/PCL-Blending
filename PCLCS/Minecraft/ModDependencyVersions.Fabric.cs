// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public License,
// v. 2.0. If a copy of the MPL was not distributed with this file, You can obtain
// one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public static partial class ModDependencyVersions {
    // Behavior checked against Fabric Loader 0.16.10 through 0.20.1.
    private static readonly char[] JavaTrimCharacters = Enumerable.Range(0, 33).Select(value => (char)value).ToArray();
    private static readonly string[] FabricOperators = [">=", "<=", ">", "<", "=", "~", "^"];
    private sealed record FabricVersion(int[] Components, string? Prerelease, bool Wildcard = false) {
        internal int Component(int index) => index < Components.Length ? Components[index] : 0;
    }

    private static ModDependencyMatchState MatchFabric(string? actual, JToken requirement, string? loaderVersion) {
        bool unknownActual = IsUnresolvedVersion(actual);
        var actualVersion = unknownActual ? null : ParseFabricVersion(actual!, allowWildcard: false);
        if (requirement is JArray alternatives) {
            bool matched = false, unknown = false;
            foreach (var value in alternatives) {
                // Fabric parses every alternative before attempting a match.
                if (value.Type != JTokenType.String ||
                    !TryMatchFabricTerms(actual, actualVersion, unknownActual, value.ToString(), loaderVersion, out var state))
                    return ModDependencyMatchState.Unknown;
                matched |= state == ModDependencyMatchState.Satisfied;
                unknown |= state == ModDependencyMatchState.Unknown;
            }
            return matched ? ModDependencyMatchState.Satisfied :
                unknown ? ModDependencyMatchState.Unknown : ModDependencyMatchState.Unsatisfied;
        }
        return requirement.Type == JTokenType.String &&
            TryMatchFabricTerms(actual, actualVersion, unknownActual, requirement.ToString(), loaderVersion, out var single)
            ? single : ModDependencyMatchState.Unknown;
    }

    private static bool TryMatchFabricTerms(string? actual, FabricVersion? actualVersion, bool unknownActual,
        string expression, string? loaderVersion, out ModDependencyMatchState result) {
        result = ModDependencyMatchState.Satisfied;
        foreach (string piece in expression.Split(' ')) {
            string term = piece.Trim(JavaTrimCharacters);
            if (term.Length == 0 || term == "*") continue;
            string relation = FabricOperators.FirstOrDefault(candidate => term.StartsWith(candidate, StringComparison.Ordinal)) ?? "";
            string expected = term[relation.Length..];
            if (expected.Length == 0) return false;
            var bound = ParseFabricVersion(expected, allowWildcard: true);
            if ((bound is null && relation is ">" or "<") ||
                (bound?.Wildcard == true && relation is not ("" or "="))) return false;

            ModDependencyMatchState termResult;
            if (unknownActual || expected.Contains("${", StringComparison.Ordinal)) {
                termResult = ModDependencyMatchState.Unknown;
            } else if (actualVersion is null || bound is null) {
                // Non-semantic versions use exact friendly-string identity when the bound is inclusive.
                termResult = AsMatch(bound?.Wildcard != true && relation is not (">" or "<") &&
                    string.Equals(actual, expected, StringComparison.Ordinal));
            } else if (bound.Wildcard) {
                termResult = MatchFabricWildcard(actualVersion, bound, loaderVersion);
            } else {
                int order = CompareFabricVersions(actualVersion, bound);
                termResult = AsMatch(relation switch {
                    ">=" => order >= 0,
                    "<=" => order <= 0,
                    ">" => order > 0,
                    "<" => order < 0,
                    "^" => order >= 0 && actualVersion.Component(0) == bound.Component(0),
                    "~" => order >= 0 && actualVersion.Component(0) == bound.Component(0) &&
                        actualVersion.Component(1) == bound.Component(1),
                    _ => order == 0
                });
            }
            if (termResult == ModDependencyMatchState.Unsatisfied || result == ModDependencyMatchState.Satisfied)
                result = termResult;
        }
        return true;
    }

    private static ModDependencyMatchState MatchFabricWildcard(FabricVersion actual, FabricVersion wildcard, string? loaderVersion) {
        var lower = wildcard with { Prerelease = "", Wildcard = false };
        if (CompareFabricVersions(actual, lower) < 0) return ModDependencyMatchState.Unsatisfied;
        bool oldMatch = actual.Component(0) == lower.Component(0) &&
            (lower.Components.Length == 1 || actual.Component(1) == lower.Component(1));
        if (lower.Components.Length < 3) return AsMatch(oldMatch);

        // Fabric Loader 0.20.0 bounds longer wildcards at the last explicit component.
        int[] upper = (int[])lower.Components.Clone();
        upper[^1] = unchecked(upper[^1] + 1);
        bool newMatch = CompareFabricVersions(actual, new(upper, "")) < 0;
        if (oldMatch == newMatch) return AsMatch(newMatch);
        var loader = loaderVersion is null ? null : ParseFabricVersion(loaderVersion, allowWildcard: false);
        if (loader is null) return ModDependencyMatchState.Unknown;
        return AsMatch(CompareFabricVersions(loader, new([0, 20, 0], null)) >= 0 ? newMatch : oldMatch);
    }

    private static FabricVersion? ParseFabricVersion(string text, bool allowWildcard) {
        int build = text.IndexOf('+');
        if (build >= 0) text = text[..build];
        int separator = text.IndexOf('-');
        string? prerelease = separator < 0 ? null : text[(separator + 1)..];
        if (!string.IsNullOrEmpty(prerelease) &&
            !Regex.IsMatch(prerelease, @"\A[-0-9A-Za-z]+(?:\.[-0-9A-Za-z]+)*\z")) return null;
        if (separator >= 0) text = text[..separator];
        string[] parts = text.Split('.');
        var numbers = new List<int>();
        bool wildcard = false;
        foreach (string part in parts) {
            if (allowWildcard && part is "*" or "x" or "X") {
                if (numbers.Count == 0 || prerelease is not null) return null;
                wildcard = true;
                continue;
            }
            if (wildcard || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return null;
            numbers.Add(number);
        }
        return new(numbers.ToArray(), prerelease, wildcard);
    }

    private static int CompareFabricVersions(FabricVersion left, FabricVersion right) {
        for (int i = 0; i < Math.Max(left.Components.Length, right.Components.Length); i++) {
            int difference = left.Component(i).CompareTo(right.Component(i));
            if (difference != 0) return difference;
        }
        if (left.Prerelease is null) return right.Prerelease is null ? 0 : 1;
        if (right.Prerelease is null) return -1;
        if (left.Prerelease.Length == 0 || right.Prerelease.Length == 0)
            return left.Prerelease.Length.CompareTo(right.Prerelease.Length);
        string[] leftIds = left.Prerelease.Split('.'), rightIds = right.Prerelease.Split('.');
        for (int i = 0; i < Math.Min(leftIds.Length, rightIds.Length); i++) {
            string leftId = leftIds[i], rightId = rightIds[i];
            bool leftNumber = IsFabricPrereleaseNumber(leftId), rightNumber = IsFabricPrereleaseNumber(rightId);
            if (leftNumber != rightNumber) return leftNumber ? -1 : 1;
            if (leftNumber && leftId.Length != rightId.Length) return leftId.Length.CompareTo(rightId.Length);
            int compare = StringComparer.Ordinal.Compare(leftId, rightId);
            if (compare != 0) return compare;
        }
        return leftIds.Length.CompareTo(rightIds.Length);
    }

    private static bool IsFabricPrereleaseNumber(string text) =>
        (text.Length == 1 || text[0] != '0') && text.All(letter => letter is >= '0' and <= '9');

    private static bool IsUnresolvedVersion(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == "未知版本" || value.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("${", StringComparison.Ordinal);

    private static ModDependencyMatchState AsMatch(bool matches) =>
        matches ? ModDependencyMatchState.Satisfied : ModDependencyMatchState.Unsatisfied;
}
