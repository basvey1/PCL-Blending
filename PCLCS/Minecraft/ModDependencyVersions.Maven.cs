// SPDX-License-Identifier: Apache-2.0
// Adapted from Apache Maven 3.8.5 ComparableVersion and VersionRange.
// Copyright The Apache Software Foundation and PCL Living Fork contributors.
// Licensed under the Apache License, Version 2.0. You may obtain a copy at
// https://www.apache.org/licenses/LICENSE-2.0
// Distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PCLCS;

public static partial class ModDependencyVersions {
    private const int MaxMavenVersionLength = 1024;
    private const int MaxMavenRangeLength = 8192;
    private static readonly string[] MavenQualifiers = ["alpha", "beta", "milestone", "rc", "snapshot", "", "sp"];

    private enum MavenItemKind { Qualifier, Group, Number }
    private sealed record MavenItem(MavenItemKind Kind, string Text, List<MavenItem>? Parts = null);
    private sealed record MavenInterval(MavenItem? Lower, bool IncludeLower, MavenItem? Upper, bool IncludeUpper);

    private static ModDependencyMatchState MatchMaven(string? actual, string range) {
        if (!TryParseMavenRange(range, out var intervals)) return ModDependencyMatchState.Unknown;
        if (intervals.Count == 0) return ModDependencyMatchState.Unsatisfied;
        if (intervals.Exists(interval => interval.Lower is null && interval.Upper is null))
            return ModDependencyMatchState.Satisfied;
        if (IsUnresolvedVersion(actual) || !TryParseMavenVersion(actual!, out var version))
            return ModDependencyMatchState.Unknown;
        foreach (var interval in intervals) {
            int lower = interval.Lower is null ? 1 : CompareMavenItems(version, interval.Lower);
            int upper = interval.Upper is null ? -1 : CompareMavenItems(version, interval.Upper);
            if ((lower > 0 || lower == 0 && interval.IncludeLower) &&
                (upper < 0 || upper == 0 && interval.IncludeUpper)) return ModDependencyMatchState.Satisfied;
        }
        return ModDependencyMatchState.Unsatisfied;
    }

    internal static bool IsMavenRangeValid(string range) => TryParseMavenRange(range, out _);

    private static bool TryParseMavenRange(string range, out List<MavenInterval> intervals) {
        intervals = new();
        if (range.Length > MaxMavenRangeLength || range.Contains("${", StringComparison.Ordinal)) return false;
        if (range.Length == 0) return true; // Maven's explicit empty range contains no version.
        string rest = range.Trim();
        if (rest.Length == 0 || rest[0] is not ('[' or '(')) {
            // A standalone Maven recommendation places no limit on the resolved version.
            if (rest.IndexOfAny(['[', ']', '(', ')', ',', '|']) >= 0) return false;
            intervals.Add(new(null, false, null, false));
            return true;
        }
        while (rest.Length > 0) {
            if (rest[0] is not ('[' or '(')) return false;
            int end = rest.IndexOfAny([']', ')'], 1);
            if (end < 0) return false;
            string body = rest[1..end].Trim();
            int separator = body.IndexOf(',');
            bool includeLower = rest[0] == '[', includeUpper = rest[end] == ']';
            MavenItem? lower = null, upper = null;
            if (separator < 0) {
                if (!includeLower || !includeUpper || !TryParseMavenVersion(body.Length == 0 ? "0" : body, out lower)) return false;
                upper = lower;
            } else {
                string left = body[..separator].Trim(), right = body[(separator + 1)..].Trim();
                if (left.Length == 0 && right.Length == 0) return false;
                if (left.Length > 0 && !TryParseMavenVersion(left, out lower) ||
                    right.Length > 0 && !TryParseMavenVersion(right, out upper)) return false;
                if (lower is not null && upper is not null) {
                    int order = CompareMavenItems(lower, upper);
                    // Keep the exact closed-range spelling [x,x] accepted by LF and Maven 3.9.9.
                    if (order > 0 || order == 0 && (!includeLower || !includeUpper)) return false;
                }
            }
            if (intervals.Count > 0) {
                var previousUpper = intervals[^1].Upper;
                if (previousUpper is null || lower is null || CompareMavenItems(lower, previousUpper) < 0) return false;
            }
            intervals.Add(new(lower, includeLower, upper, includeUpper));
            rest = rest[(end + 1)..].Trim();
            if (rest.StartsWith(',')) rest = rest[1..].TrimStart();
        }
        return true;
    }

    private static bool TryParseMavenVersion(string version, out MavenItem? result) {
        result = null;
        if (version.Length is 0 or > MaxMavenVersionLength ||
            version.IndexOfAny(['[', ']', '(', ')', ',', '|']) >= 0 ||
            version.Contains("${", StringComparison.Ordinal)) return false;
        version = version.ToLowerInvariant();
        var root = new List<MavenItem>();
        var parents = new Stack<List<MavenItem>>();
        var current = root;
        int offset = 0;
        bool numeric = false;
        for (int i = 0; i < version.Length; i++) {
            char letter = version[i];
            if (letter is '.' or '-') {
                current.Add(i == offset ? new(MavenItemKind.Number, "") : Token(version[offset..i], numeric));
                offset = i + 1;
                if (letter == '-') OpenGroup();
            } else {
                bool nextNumeric = char.IsDigit(letter);
                if (i > offset && numeric != nextNumeric) {
                    current.Add(Token(version[offset..i], numeric, nextNumeric));
                    offset = i;
                    OpenGroup();
                }
                numeric = nextNumeric;
            }
        }
        if (offset < version.Length) current.Add(Token(version[offset..], numeric));
        Normalize(current);
        while (parents.TryPop(out var parent)) Normalize(parent);
        result = new(MavenItemKind.Group, "", root);
        return true;

        void OpenGroup() {
            var child = new List<MavenItem>();
            current.Add(new(MavenItemKind.Group, "", child));
            parents.Push(current);
            current = child;
        }

        static void Normalize(List<MavenItem> items) {
            for (int i = items.Count - 1; i >= 0; i--) {
                var item = items[i];
                if (item.Kind == MavenItemKind.Group) {
                    if (item.Parts!.Count == 0) items.RemoveAt(i);
                } else if (item.Text.Length == 0) {
                    items.RemoveAt(i);
                } else break;
            }
        }

        static MavenItem Token(string text, bool isNumber, bool followedByNumber = false) {
            if (isNumber) {
                if (text.Any(c => c is < '0' or > '9'))
                    text = string.Concat(text.Select(c => (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c))));
                return new(MavenItemKind.Number, text.TrimStart('0'));
            }
            text = text switch {
                "a" when followedByNumber => "alpha",
                "b" when followedByNumber => "beta",
                "m" when followedByNumber => "milestone",
                "ga" or "final" or "release" => "",
                "cr" => "rc",
                _ => text
            };
            return new(MavenItemKind.Qualifier, text);
        }
    }

    private static int CompareMavenItems(MavenItem? left, MavenItem? right) {
        if (left is null) return right is null ? 0 : -Math.Sign(CompareMavenItems(right, null));
        if (right is not null && left.Kind != right.Kind) return left.Kind.CompareTo(right.Kind);
        switch (left.Kind) {
            case MavenItemKind.Number:
                string rightNumber = right?.Text ?? "";
                int size = left.Text.Length.CompareTo(rightNumber.Length);
                return size != 0 ? size : StringComparer.Ordinal.Compare(left.Text, rightNumber);
            case MavenItemKind.Qualifier:
                string rightQualifier = right?.Text ?? "";
                int order = QualifierRank(left.Text).CompareTo(QualifierRank(rightQualifier));
                return order != 0 ? order : StringComparer.Ordinal.Compare(left.Text, rightQualifier);
            default:
                var leftParts = left.Parts!;
                var rightParts = right?.Parts;
                int rightCount = rightParts?.Count ?? 0;
                for (int i = 0; i < Math.Max(leftParts.Count, rightCount); i++) {
                    int comparison = CompareMavenItems(
                        i < leftParts.Count ? leftParts[i] : null, i < rightCount ? rightParts![i] : null);
                    if (comparison != 0) return comparison;
                }
                return 0;
        }

        static int QualifierRank(string text) {
            int rank = Array.IndexOf(MavenQualifiers, text);
            return rank < 0 ? MavenQualifiers.Length : rank;
        }
    }
}
