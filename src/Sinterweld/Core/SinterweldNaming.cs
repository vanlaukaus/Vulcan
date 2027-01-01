using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Sinterweld.Core
{
    internal static class SinterweldNaming
    {
        public static string GeneratePartId(string title)
        {
            // KSP replaces '_' with '.' in AvailablePart.name.
            string slug = Slugify(title);
            string hash = ShortHex(Guid.NewGuid().ToString("N"));
            return $"sinterweld-{slug}-{hash}";
        }

        public static string Slugify(string input)
        {
            if (string.IsNullOrEmpty(input))
                return "part";

            var sb = new StringBuilder(input.Length);
            bool lastDash = true;
            foreach (char c in input)
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    sb.Append(c);
                    lastDash = false;
                }
                else if (c >= 'A' && c <= 'Z')
                {
                    sb.Append((char)(c + 32));
                    lastDash = false;
                }
                else if (!lastDash)
                {
                    sb.Append('-');
                    lastDash = true;
                }
            }

            while (sb.Length > 0 && sb[sb.Length - 1] == '-')
                sb.Length--;

            if (sb.Length > 36)
            {
                sb.Length = 36;
                while (sb.Length > 0 && sb[sb.Length - 1] == '-')
                    sb.Length--;
            }

            return sb.Length == 0 ? "part" : sb.ToString();
        }

        public static string SanitizeFileName(string input)
        {
            if (string.IsNullOrEmpty(input))
                return "sinterweld-part";

            string result = input;
            foreach (char c in Path.GetInvalidFileNameChars())
                result = result.Replace(c, '-');
            return result;
        }

        // PartLoader.ParsePart splits node_stack_* keys on '_' and keeps only the first token.
        public static string MakeAttachNodeId(string sourcePartName, int ordinal)
        {
            var sb = new StringBuilder(16);
            if (!string.IsNullOrEmpty(sourcePartName))
            {
                foreach (char c in sourcePartName)
                {
                    if (char.IsLetterOrDigit(c))
                    {
                        sb.Append(c);
                        if (sb.Length >= 12)
                            break;
                    }
                }
            }

            if (sb.Length == 0)
                sb.Append('n');

            sb.Append(ordinal.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        public static string NormalizeModId(string folderName)
        {
            if (string.IsNullOrEmpty(folderName))
                return null;

            var sb = new StringBuilder(folderName.Length);
            foreach (char c in folderName)
            {
                if (!char.IsWhiteSpace(c))
                    sb.Append(c);
            }

            return sb.Length == 0 ? null : sb.ToString();
        }

        public static string TopLevelDir(string urlPath)
        {
            if (string.IsNullOrEmpty(urlPath))
                return null;

            int slash = urlPath.IndexOf('/');
            return slash < 0 ? urlPath : urlPath.Substring(0, slash);
        }

        public static string ShortHex(string input)
        {
            using (var sha = SHA1.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                var sb = new StringBuilder(8);
                for (int i = 0; i < 4; i++)
                    sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }

    internal static class ConfigFormat
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Float(float v) => v.ToString("R", Inv);

        public static string Double(double v) => v.ToString("R", Inv);

        public static string Vec2(Vector2 v) =>
            string.Format(Inv, "{0:R},{1:R}", v.x, v.y);

        public static string Vec3(Vector3 v) =>
            string.Format(Inv, "{0:R},{1:R},{2:R}", v.x, v.y, v.z);

        public static string Vec4(Vector4 v) =>
            string.Format(Inv, "{0:R},{1:R},{2:R},{3:R}", v.x, v.y, v.z, v.w);

        public static string Quat(Quaternion q) =>
            string.Format(Inv, "{0:R},{1:R},{2:R},{3:R}", q.x, q.y, q.z, q.w);

        public static string Color(Color c) =>
            string.Format(Inv, "{0:R},{1:R},{2:R},{3:R}", c.r, c.g, c.b, c.a);

        public static string Matrix4x4(Matrix4x4 m) =>
            string.Format(
                Inv,
                "{0:R},{1:R},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R},{8:R},{9:R},{10:R},{11:R},{12:R},{13:R},{14:R},{15:R}",
                m.m00, m.m01, m.m02, m.m03,
                m.m10, m.m11, m.m12, m.m13,
                m.m20, m.m21, m.m22, m.m23,
                m.m30, m.m31, m.m32, m.m33
            );

        public static bool TryParseFloat(string s, out float value) =>
            float.TryParse(s, NumberStyles.Float, Inv, out value);

        public static bool TryParseVec2(string s, out Vector2 value)
        {
            value = Vector2.zero;
            if (string.IsNullOrEmpty(s))
                return false;
            string[] parts = s.Split(',');
            if (parts.Length < 2)
                return false;
            if (TryParseFloat(parts[0], out float x) && TryParseFloat(parts[1], out float y))
            {
                value = new Vector2(x, y);
                return true;
            }
            return false;
        }

        public static bool TryParseVec3(string s, out Vector3 value)
        {
            value = Vector3.zero;
            if (string.IsNullOrEmpty(s))
                return false;
            string[] parts = s.Split(',');
            if (parts.Length < 3)
                return false;
            if (
                TryParseFloat(parts[0], out float x)
                && TryParseFloat(parts[1], out float y)
                && TryParseFloat(parts[2], out float z)
            )
            {
                value = new Vector3(x, y, z);
                return true;
            }
            return false;
        }

        public static bool TryParseVec4(string s, out Vector4 value)
        {
            value = Vector4.zero;
            if (string.IsNullOrEmpty(s))
                return false;
            string[] parts = s.Split(',');
            if (parts.Length < 4)
                return false;
            if (
                TryParseFloat(parts[0], out float x)
                && TryParseFloat(parts[1], out float y)
                && TryParseFloat(parts[2], out float z)
                && TryParseFloat(parts[3], out float w)
            )
            {
                value = new Vector4(x, y, z, w);
                return true;
            }
            return false;
        }

        public static bool TryParseQuat(string s, out Quaternion value)
        {
            value = Quaternion.identity;
            if (!TryParseVec4(s, out Vector4 v))
                return false;
            value = new Quaternion(v.x, v.y, v.z, v.w);
            return true;
        }

        public static bool TryParseColor(string s, out Color value)
        {
            value = UnityEngine.Color.white;
            if (!TryParseVec4(s, out Vector4 v))
                return false;
            value = new Color(v.x, v.y, v.z, v.w);
            return true;
        }

        public static bool TryParseMatrix4x4(string s, out Matrix4x4 value)
        {
            value = UnityEngine.Matrix4x4.identity;
            if (string.IsNullOrEmpty(s))
                return false;
            string[] parts = s.Split(',');
            if (parts.Length < 16)
                return false;

            var f = new float[16];
            for (int i = 0; i < 16; i++)
            {
                if (!TryParseFloat(parts[i], out f[i]))
                    return false;
            }

            value = new Matrix4x4
            {
                m00 = f[0],  m01 = f[1],  m02 = f[2],  m03 = f[3],
                m10 = f[4],  m11 = f[5],  m12 = f[6],  m13 = f[7],
                m20 = f[8],  m21 = f[9],  m22 = f[10], m23 = f[11],
                m30 = f[12], m31 = f[13], m32 = f[14], m33 = f[15],
            };
            return true;
        }
    }
}
