// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Text;

namespace PCLCS;

public static class FabricDependencyOverrideFile {
    public const string RelativePath = "config/fabric_loader_dependencies.json";
    private const int MaxBytes = 256 * 1024;
    public static string PathIn(string gameFolder) => Path.Combine(gameFolder, RelativePath);

    public static string? Read(string path) {
        try {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) return "";
            var buffer = new byte[(int)stream.Length];
            stream.ReadExactly(buffer);
            return stream.ReadByte() < 0 ? Decode(buffer) : "";
        } catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) {
            return null;
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException) {
            return "";
        }
    }

    internal static string Decode(byte[] bytes) {
        if (bytes.Length > MaxBytes) return "";
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return ""; }
    }
}
