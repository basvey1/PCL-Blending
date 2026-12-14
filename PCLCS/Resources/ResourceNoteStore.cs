// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MeloongCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

/// <summary>One note snapshot and writer for both launcher interfaces.</summary>
public sealed class ResourceNoteStore {
    public const int MaxLength = 2000;
    private const int MaxCount = 5000;
    private const int MaxBytes = 4 * 1024 * 1024;
    public static ResourceNoteStore LauncherWide { get; } = new(Path.Combine(Paths.Base, "PCL", "ResourceNotes.json"));
    private readonly object gate = new();
    private Dictionary<string, string>? notes;

    private ResourceNoteStore(string path) => FilePath = path;

    public string FilePath { get; }
    public event EventHandler<EventArgs>? Changed;

    public void WarmCache() {
        lock (gate) _ = Load();
    }

    public string? Get(ResourceFavoriteIdentity identity) {
        lock (gate) return Load().TryGetValue(identity.ToString(), out string? note) ? note : null;
    }

    public bool HasAny(IEnumerable<ResourceFavoriteIdentity> identities) {
        lock (gate) {
            var current = Load();
            return current.Count > 0 && identities.Any(identity => current.ContainsKey(identity.ToString()));
        }
    }

    public bool TrySet(ResourceFavoriteIdentity identity, string? text, out Exception? error) {
        string key = identity.ToString();
        string note = (text ?? "").Replace("\r\n", "\n").Trim();
        if (note.Length > MaxLength) note = note[..MaxLength];
        try {
            lock (gate) {
                // Start from the file as it is now so other saved notes are preserved.
                var current = Read();
                if (note.Length == 0) current.Remove(key);
                else {
                    if (!current.ContainsKey(key) && current.Count >= MaxCount) throw new InvalidDataException("备注数量已达上限。");
                    current[key] = note;
                }
                string serialized = new JObject {
                    ["Schema"] = 1,
                    ["Notes"] = new JObject(current.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new JProperty(pair.Key, pair.Value)))
                }.ToString(Formatting.Indented);
                byte[] bytes = new UTF8Encoding(false).GetBytes(serialized);
                if (bytes.Length > MaxBytes) throw new InvalidDataException("备注数据已达上限。");
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                AtomicWrite(bytes);
                notes = current;
            }
        } catch (Exception failure) {
            error = failure;
            return false;
        }
        error = null;
        if (Changed is { } callbacks)
            foreach (EventHandler<EventArgs> callback in callbacks.GetInvocationList())
                try { callback(this, EventArgs.Empty); }
                catch (Exception failure) { Logger.Warn(failure, "刷新资源备注显示失败", LogBehavior.None); }
        return true;
    }

    private Dictionary<string, string> Load() {
        if (notes is not null) return notes;
        try { return notes = Read(); }
        catch (Exception error) {
            Logger.Warn(error, "读取资源备注失败，已保留原备注文件", LogBehavior.None);
            return notes = new(StringComparer.Ordinal);
        }
    }

    private Dictionary<string, string> Read() {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(FilePath)) return result;
        if (new FileInfo(FilePath).Length > MaxBytes) throw new InvalidDataException("备注文件过大。");
        JObject root = JObject.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
        if (root["Schema"]?.Type != JTokenType.Integer || (int)root["Schema"]! != 1 || root["Notes"] is not JObject saved)
            throw new InvalidDataException("无法识别备注文件格式。");
        foreach (var property in saved.Properties())
            if (property.Value.Type == JTokenType.String && (string?)property.Value is { Length: > 0 } text)
                result[property.Name] = text.Length > MaxLength ? text[..MaxLength] : text;
        return result;
    }

    private void AtomicWrite(byte[] bytes) {
        string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(FilePath)) File.Replace(temporary, FilePath, null); else File.Move(temporary, FilePath);
        } finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
