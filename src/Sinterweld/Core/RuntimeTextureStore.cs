using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace Sinterweld.Core
{
    internal static class RuntimeTextureStore
    {
        public const string SolidPrefix = "__SOLID__:";
        public const string StexPrefix = "__STEX__:";
        public const string LegacyVtexPrefix = "__VTEX__:";

        private static readonly Dictionary<string, Texture2D> SolidCache =
            new Dictionary<string, Texture2D>(StringComparer.Ordinal);

        public static bool IsRuntimeTextureFileMarker(string url)
        {
            if (string.IsNullOrEmpty(url))
                return false;
            return url.StartsWith(StexPrefix, StringComparison.Ordinal)
                || url.StartsWith(LegacyVtexPrefix, StringComparison.Ordinal);
        }

        public static bool TryExtractRuntimeTextureFileName(string url, out string fileName)
        {
            fileName = null;
            if (string.IsNullOrEmpty(url))
                return false;
            if (url.StartsWith(StexPrefix, StringComparison.Ordinal))
            {
                fileName = url.Substring(StexPrefix.Length);
                return true;
            }
            if (url.StartsWith(LegacyVtexPrefix, StringComparison.Ordinal))
            {
                fileName = url.Substring(LegacyVtexPrefix.Length);
                return true;
            }
            return false;
        }

        public static bool IsRuntimeMarker(string url)
        {
            if (string.IsNullOrEmpty(url))
                return false;
            return url.StartsWith(SolidPrefix, StringComparison.Ordinal)
                || IsRuntimeTextureFileMarker(url);
        }

        public static bool IsLinearTextureProperty(string propertyName, string shaderName = null)
        {
            if (string.IsNullOrEmpty(propertyName))
                return false;

            // ConformalDecals text SDF masks use linear R8 in _Decal.
            if (
                !string.IsNullOrEmpty(shaderName)
                && string.Equals(propertyName, "_Decal", StringComparison.Ordinal)
                && shaderName.IndexOf("ConformalDecals/Decal/Text", StringComparison.OrdinalIgnoreCase) >= 0
            )
            {
                return true;
            }

            return propertyName.IndexOf("Bump", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("Normal", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("Metal", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("Gloss", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("Rough", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("AO", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("Occ", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("Mask", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("TeamColor", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal sealed class CaptureSession
        {
            private readonly struct TextureCacheKey : IEquatable<TextureCacheKey>
            {
                public readonly Texture Texture;
                public readonly bool IsLinear;
                public readonly bool AllowCpuRead;

                public TextureCacheKey(Texture texture, bool isLinear, bool allowCpuRead)
                {
                    Texture = texture;
                    IsLinear = isLinear;
                    AllowCpuRead = allowCpuRead;
                }

                public bool Equals(TextureCacheKey other)
                {
                    return ReferenceEquals(Texture, other.Texture)
                        && IsLinear == other.IsLinear
                        && AllowCpuRead == other.AllowCpuRead;
                }

                public override bool Equals(object obj) => obj is TextureCacheKey other && Equals(other);

                public override int GetHashCode()
                {
                    unchecked
                    {
                        int hash = Texture != null ? Texture.GetHashCode() : 0;
                        hash = (hash * 397) ^ (IsLinear ? 1 : 0);
                        hash = (hash * 397) ^ (AllowCpuRead ? 1 : 0);
                        return hash;
                    }
                }
            }

            private readonly string _partIdPrefix;
            private readonly Dictionary<TextureCacheKey, string> _byObject =
                new Dictionary<TextureCacheKey, string>();
            private readonly Dictionary<string, string> _byHash =
                new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly List<KeyValuePair<string, byte[]>> _pendingFiles =
                new List<KeyValuePair<string, byte[]>>();

            public int PendingFileCount => _pendingFiles.Count;

            public CaptureSession(string partId)
            {
                _partIdPrefix = SinterweldNaming.SanitizeFileName(partId);
            }

            public bool TryCapture(
                Texture tex,
                bool isLinear,
                out string markerUrl,
                bool allowCpuRead = true
            )
            {
                markerUrl = null;
                if (tex == null || tex is Cubemap || tex is Texture3D)
                    return false;

                var cacheKey = new TextureCacheKey(tex, isLinear, allowCpuRead);
                if (_byObject.TryGetValue(cacheKey, out string cached))
                {
                    markerUrl = cached;
                    return cached != null;
                }

                try
                {
                    Color32[] pixels = ReadPixelsSafe(tex, isLinear, allowCpuRead, out int width, out int height);
                    if (pixels == null || width <= 0 || height <= 0)
                    {
                        _byObject[cacheKey] = null;
                        return false;
                    }

                    if (width <= 8 && height <= 8 && TryGetUniformColor(pixels, out Color32 solid))
                    {
                        markerUrl = FormatSolidMarker(solid);
                        _byObject[cacheKey] = markerUrl;
                        return true;
                    }

                    byte[] pngBytes = EncodePixelsToPng(pixels, width, height, isLinear);
                    if (pngBytes == null || pngBytes.Length == 0)
                    {
                        _byObject[cacheKey] = null;
                        return false;
                    }

                    markerUrl = RegisterPngBytes(pngBytes);
                    _byObject[cacheKey] = markerUrl;
                    return true;
                }
                catch (Exception ex)
                {
                    SinterweldLog.Exception($"Failed to capture runtime texture '{tex.name}'", ex);
                    _byObject[cacheKey] = null;
                    return false;
                }
            }

            public string AdoptNestedRuntimeTexUrl(string url)
            {
                if (!TryExtractRuntimeTextureFileName(url, out string srcName))
                    return url;

                string srcPath = SinterweldRegistry.ResolveRuntimeTexAbsPath(srcName);
                if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath))
                    return url;

                try
                {
                    byte[] bytes = File.ReadAllBytes(srcPath);
                    return RegisterPngBytes(bytes);
                }
                catch (Exception ex)
                {
                    SinterweldLog.Exception($"Failed to copy nested runtime texture '{srcPath}'", ex);
                    return url;
                }
            }

            public void FlushToDisk()
            {
                if (_pendingFiles.Count == 0)
                    return;

                string dir = SinterweldRegistry.GetStexAbsDir();
                Directory.CreateDirectory(dir);

                for (int i = 0; i < _pendingFiles.Count; i++)
                {
                    string path = Path.Combine(dir, _pendingFiles[i].Key);
                    File.WriteAllBytes(path, _pendingFiles[i].Value);
                }
            }

            private string RegisterPngBytes(byte[] pngBytes)
            {
                string hash = ComputeSha256Hex(pngBytes);
                if (_byHash.TryGetValue(hash, out string existing))
                    return existing;

                string fileName = $"{_partIdPrefix}_t{_pendingFiles.Count}.png";
                string marker = StexPrefix + fileName;
                _byHash[hash] = marker;
                _pendingFiles.Add(new KeyValuePair<string, byte[]>(fileName, pngBytes));
                return marker;
            }
        }

        public static Texture2D ResolveRuntimeTexture(
            string url,
            bool isLinear,
            string ownerPartName,
            Dictionary<string, Texture2D> buildCache,
            bool clampWrap = false
        )
        {
            if (string.IsNullOrEmpty(url))
                return null;

            if (url.StartsWith(SolidPrefix, StringComparison.Ordinal))
                return ResolveSolidTexture(url, isLinear);

            if (TryExtractRuntimeTextureFileName(url, out string fileName))
                return ResolveRuntimeTexFile(fileName, isLinear, clampWrap, ownerPartName, buildCache);

            return null;
        }

        private static Texture2D ResolveSolidTexture(string url, bool isLinear)
        {
            string cacheKey = (isLinear ? "L|" : "S|") + url;
            if (SolidCache.TryGetValue(cacheKey, out Texture2D cached) && cached != null)
                return cached;

            if (!TryParseSolidMarker(url, out Color32 c))
                return null;

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false, linear: isLinear)
            {
                name = url,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Point,
            };
            tex.SetPixels32(new[] { c, c, c, c });
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);

            SolidCache[cacheKey] = tex;
            return tex;
        }

        private static Texture2D ResolveRuntimeTexFile(
            string fileName,
            bool isLinear,
            bool clampWrap,
            string ownerPartName,
            Dictionary<string, Texture2D> buildCache
        )
        {
            string cacheKey = (isLinear ? "L|" : "S|") + (clampWrap ? "C|" : "R|") + fileName;
            if (buildCache != null && buildCache.TryGetValue(cacheKey, out Texture2D cached) && cached != null)
                return cached;

            string absPath = SinterweldRegistry.ResolveRuntimeTexAbsPath(fileName);
            if (string.IsNullOrEmpty(absPath) || !File.Exists(absPath))
            {
                SinterweldLog.Warn($"Runtime texture '{fileName}' is missing for '{ownerPartName}'.");
                return null;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(absPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true, linear: isLinear)
                {
                    name = fileName,
                    wrapMode = clampWrap ? TextureWrapMode.Clamp : TextureWrapMode.Repeat,
                    filterMode = FilterMode.Bilinear,
                    anisoLevel = 4,
                };

                if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: true))
                {
                    UnityEngine.Object.DestroyImmediate(tex);
                    SinterweldLog.Warn($"Failed to decode PNG runtime texture '{absPath}'.");
                    return null;
                }

                SinterweldRegistry.RegisterOwnedAsset(ownerPartName, tex);
                if (buildCache != null)
                    buildCache[cacheKey] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Failed to load runtime texture '{absPath}'", ex);
                return null;
            }
        }

        private static Color32[] ReadPixelsSafe(
            Texture tex,
            bool isLinear,
            bool allowCpuRead,
            out int width,
            out int height
        )
        {
            width = tex.width;
            height = tex.height;
            if (width <= 0 || height <= 0)
                return null;

            // Direct CPU readback avoids GPU sRGB/linear blit conversion for CPU-baked textures
            // (e.g. ReforgedRedux). GPU-only uploads like ConformalDecals opt out via allowCpuRead=false.
            if (allowCpuRead && tex is Texture2D readableTex && readableTex.isReadable)
            {
                Color32[] cpuPixels = readableTex.GetPixels32();
                if (cpuPixels != null && cpuPixels.Length == width * height)
                    return cpuPixels;
            }

            RenderTextureReadWrite rw = isLinear
                ? RenderTextureReadWrite.Linear
                : RenderTextureReadWrite.sRGB;
            RenderTexture prevActive = RenderTexture.active;
            bool prevSrgbWrite = GL.sRGBWrite;
            RenderTexture tempRt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, rw);
            Texture2D readback = null;
            try
            {
                GL.sRGBWrite = !isLinear;
                Graphics.Blit(tex, tempRt);
                RenderTexture.active = tempRt;
                readback = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: isLinear);
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0, recalculateMipMaps: false);
                readback.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                return readback.GetPixels32();
            }
            finally
            {
                GL.sRGBWrite = prevSrgbWrite;
                RenderTexture.active = prevActive;
                RenderTexture.ReleaseTemporary(tempRt);
                if (readback != null)
                    UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        private static byte[] EncodePixelsToPng(Color32[] pixels, int width, int height, bool isLinear)
        {
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: isLinear);
            try
            {
                copy.SetPixels32(pixels);
                copy.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                return ImageConversion.EncodeToPNG(copy);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        private static bool TryGetUniformColor(Color32[] pixels, out Color32 first)
        {
            first = pixels[0];
            for (int i = 1; i < pixels.Length; i++)
            {
                Color32 p = pixels[i];
                if (p.r != first.r || p.g != first.g || p.b != first.b || p.a != first.a)
                    return false;
            }
            return true;
        }

        private static string FormatSolidMarker(Color32 c)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}{1},{2},{3},{4}",
                SolidPrefix,
                c.r,
                c.g,
                c.b,
                c.a
            );
        }

        private static bool TryParseSolidMarker(string marker, out Color32 color)
        {
            color = default;
            string body = marker.Substring(SolidPrefix.Length);
            string[] parts = body.Split(',');
            if (parts.Length != 4)
                return false;

            if (
                byte.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b)
                && byte.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte a)
            )
            {
                color = new Color32(r, g, b, a);
                return true;
            }
            return false;
        }

        private static string ComputeSha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var chars = new char[hash.Length * 2];
                const string hex = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    chars[i * 2] = hex[hash[i] >> 4];
                    chars[i * 2 + 1] = hex[hash[i] & 0xF];
                }
                return new string(chars);
            }
        }
    }
}
