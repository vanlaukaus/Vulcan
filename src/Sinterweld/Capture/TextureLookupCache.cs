using System.Collections.Generic;
using UnityEngine;

namespace Sinterweld.Capture
{
    // Never access GameDatabase.TextureInfo.normalMap: its getter runs BitmapToUnityNormalMap()
    // and replaces info.texture in-place.
    internal sealed class TextureLookupCache
    {
        private Dictionary<Texture, GameDatabase.TextureInfo> _reverseMap;

        public bool TryResolve(Texture tex, out string url, out bool isNormalMap)
        {
            url = null;
            isNormalMap = false;

            if (tex == null)
                return false;

            if (!(tex is Texture2D))
                return false;

            GameDatabase gdb = GameDatabase.Instance;
            if (gdb == null)
                return false;

            if (!string.IsNullOrEmpty(tex.name))
            {
                GameDatabase.TextureInfo byName = gdb.GetTextureInfo(tex.name);
                if (byName != null && ReferenceEquals(byName.texture, tex))
                {
                    url = byName.name;
                    isNormalMap = byName.isNormalMap;
                    return true;
                }
            }

            EnsureReverseMap(gdb);
            if (_reverseMap.TryGetValue(tex, out GameDatabase.TextureInfo info))
            {
                url = info.name;
                isNormalMap = info.isNormalMap;
                return true;
            }

            // Do not fall back to name lookup: mods like ReforgedRedux clone Texture2D instances
            // under the original texture name.
            return false;
        }

        private void EnsureReverseMap(GameDatabase gdb)
        {
            if (_reverseMap != null)
                return;

            Sinterweld.Core.SinterweldLog.Trace(
                $"TextureLookupCache: building reverse map ({gdb.databaseTexture.Count} entries)"
            );
            _reverseMap = new Dictionary<Texture, GameDatabase.TextureInfo>(gdb.databaseTexture.Count);
            foreach (GameDatabase.TextureInfo info in gdb.databaseTexture)
            {
                if (info?.texture != null && !_reverseMap.ContainsKey(info.texture))
                    _reverseMap[info.texture] = info;
            }
            Sinterweld.Core.SinterweldLog.Trace(
                $"TextureLookupCache: reverse map ready ({_reverseMap.Count} keys)"
            );
        }
    }
}
