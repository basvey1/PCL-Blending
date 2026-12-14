// SPDX-License-Identifier: MPL-2.0
using System;
using System.Globalization;

namespace PCLCS;

/// <summary>The current official PCL account. Credential fields are populated only after consent.</summary>
public sealed class PclMicrosoftSession(string name, Guid uuid)
{
    public string Name { get; } = name;
    public Guid Uuid { get; } = uuid;
    public string? AccessToken { get; init; }
    public string? RefreshToken { get; init; }
    public long ExpiresAt { get; init; }
}

public sealed partial class LegacySettingsEngine<TInstance, TEntry, TPlan>
{
    private static readonly string[] MicrosoftSessionFields = ["Name", "Uuid", "OAuthRefresh", "Access", "ProfileJson", "Expires"];

    public PclMicrosoftSession? ReadOfficialMicrosoftSession(bool includeCredentials = false)
    {
        using var source = host.OpenRegistry("PCL", false, false);
        if (source?.GetValue("Identify", null, true) is not string identify || string.IsNullOrWhiteSpace(identify))
            return null;

        var keys = host.IdentifyCandidates(identify);
        string? migrated = Convert.ToString(source.GetValue("CacheMsV2Migrated"), CultureInfo.InvariantCulture);
        var currentPrefix = Array.Exists(MicrosoftSessionFields, field => source.GetValue("CacheMsV2" + field) is not null) ||
                            string.Equals(migrated, "true", StringComparison.OrdinalIgnoreCase) || migrated == "1"
            ? "CacheMsV2" : "CacheMs";
        string? Decode(string field)
        {
            var key = currentPrefix + field;
            return source.GetValue(key, null, true) is string value && entries().TryGetValue(key, out var entry)
                ? DecodeAccountWithKeys(entry, value, keys)
                : null;
        }

        var name = Decode("Name");
        if (string.IsNullOrWhiteSpace(name) || !Guid.TryParse(Decode("Uuid"), out var uuid) || uuid == Guid.Empty ||
            source.GetValue(currentPrefix + "OAuthRefresh", null, true) is not string { Length: > 0 })
            return null;

        if (!includeCredentials)
            return new(name, uuid);

        var refresh = Decode("OAuthRefresh");
        if (string.IsNullOrWhiteSpace(refresh))
            return null;
        long.TryParse(Decode("Expires"), NumberStyles.None, CultureInfo.InvariantCulture, out long expiresAt);
        return new(name, uuid) { AccessToken = Decode("Access"), RefreshToken = refresh, ExpiresAt = expiresAt };
    }
}
