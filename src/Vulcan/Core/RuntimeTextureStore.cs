using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace Vulcan.Core
{
    internal static class RuntimeTextureStore
    {
        public const string SolidPrefix = "__SOLID__:";
        public const string VtexPrefix = "__VTEX__:";

        private static readonly Dictionary<string, Texture2D> SolidCache =
            new Dictionary<string, Texture2D>(StringComparer.Ordinal);

        public static bool IsRuntimeMarker(string url)
        {
            if (string.IsNullOrEmpty(url))
                return false;
            return url.StartsWith(SolidPrefix, StringComparison.Ordinal)
                || url.StartsWith(VtexPrefix, StringComparison.Ordinal);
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
            private readonly string _partIdPrefix;
            private readonly Dictionary<Texture, string> _byObject = new Dictionary<Texture, string>();
            private readonly Dictionary<string, string> _byHash =
                new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly List<KeyValuePair<string, byte[]>> _pendingFiles =
                new List<KeyValuePair<string, byte[]>>();

            public int PendingFileCount => _pendingFiles.Count;

            public CaptureSession(string partId)
            {
                _partIdPrefix = VulcanNaming.SanitizeFileName(partId);
            }

            public bool TryCapture(Texture tex, bool isLinear, out string markerUrl)
            {
                markerUrl = null;
                if (tex == null || tex is Cubemap || tex is Texture3D)
                    return false;

                if (_byObject.TryGetValue(tex, out string cached))
                {
                    markerUrl = cached;
                    return cached != null;
                }

                try
                {
                    Color32[] pixels = ReadPixelsSafe(tex, isLinear, out int width, out int height);
                    if (pixels == null || width <= 0 || height <= 0)
                    {
                        _byObject[tex] = null;
                        return false;
                    }

                    if (width <= 8 && height <= 8 && TryGetUniformColor(pixels, out Color32 solid))
                    {
                        markerUrl = FormatSolidMarker(solid);
                        _byObject[tex] = markerUrl;
                        return true;
                    }

                    byte[] pngBytes = EncodePixelsToPng(pixels, width, height, isLinear);
                    if (pngBytes == null || pngBytes.Length == 0)
                    {
                        _byObject[tex] = null;
                        return false;
                    }

                    markerUrl = RegisterPngBytes(pngBytes);
                    _byObject[tex] = markerUrl;
                    return true;
                }
                catch (Exception ex)
                {
                    VulcanLog.Exception($"Failed to capture runtime texture '{tex.name}'", ex);
                    _byObject[tex] = null;
                    return false;
                }
            }

            public string AdoptNestedVtexUrl(string url)
            {
                if (string.IsNullOrEmpty(url) || !url.StartsWith(VtexPrefix, StringComparison.Ordinal))
                    return url;

                string srcName = url.Substring(VtexPrefix.Length);
                string srcPath = VulcanRegistry.GetVtexAbsPath(srcName);
                if (!File.Exists(srcPath))
                    return url;

                try
                {
                    byte[] bytes = File.ReadAllBytes(srcPath);
                    return RegisterPngBytes(bytes);
                }
                catch (Exception ex)
                {
                    VulcanLog.Exception($"Failed to copy nested runtime texture '{srcPath}'", ex);
                    return url;
                }
            }

            public void FlushToDisk()
            {
                if (_pendingFiles.Count == 0)
                    return;

                string dir = VulcanRegistry.GetVtexAbsDir();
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
                string marker = VtexPrefix + fileName;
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

            if (url.StartsWith(VtexPrefix, StringComparison.Ordinal))
                return ResolveVtexFile(url, isLinear, clampWrap, ownerPartName, buildCache);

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

        private static Texture2D ResolveVtexFile(
            string url,
            bool isLinear,
            bool clampWrap,
            string ownerPartName,
            Dictionary<string, Texture2D> buildCache
        )
        {
            string fileName = url.Substring(VtexPrefix.Length);
            string cacheKey = (isLinear ? "L|" : "S|") + (clampWrap ? "C|" : "R|") + fileName;
            if (buildCache != null && buildCache.TryGetValue(cacheKey, out Texture2D cached) && cached != null)
                return cached;

            string absPath = VulcanRegistry.GetVtexAbsPath(fileName);
            if (!File.Exists(absPath))
            {
                VulcanLog.Warn($"Runtime texture '{absPath}' is missing for '{ownerPartName}'.");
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
                    VulcanLog.Warn($"Failed to decode PNG runtime texture '{absPath}'.");
                    return null;
                }

                VulcanRegistry.RegisterOwnedAsset(ownerPartName, tex);
                if (buildCache != null)
                    buildCache[cacheKey] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                VulcanLog.Exception($"Failed to load runtime texture '{absPath}'", ex);
                return null;
            }
        }

        private static Color32[] ReadPixelsSafe(Texture tex, bool isLinear, out int width, out int height)
        {
            width = tex.width;
            height = tex.height;
            if (width <= 0 || height <= 0)
                return null;

            // Always read back from the GPU: GPU-only uploads (e.g. ConformalDecals' Graphics.CopyTexture)
            // leave isReadable Texture2D CPU buffers uninitialized (0xCD grey).
            RenderTextureReadWrite rw = isLinear
                ? RenderTextureReadWrite.Linear
                : RenderTextureReadWrite.Default;
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture tempRt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, rw);
            Texture2D readback = null;
            try
            {
                Graphics.Blit(tex, tempRt);
                RenderTexture.active = tempRt;
                readback = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: isLinear);
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0, recalculateMipMaps: false);
                readback.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                return readback.GetPixels32();
            }
            finally
            {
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
