using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using NMSL.Shared.Dto;

namespace NMSL.Mod
{
    /// <summary>
    /// Procedural + custom avatar art for the hold-Tab roster.
    /// Custom PNGs are staged by the platform client as <c>local_avatar.png</c>
    /// under the game data dir (and optionally AppData). Procedural textures are
    /// baked with Unity-correct bottom-up pixel order.
    /// </summary>
    internal static class AvatarArt
    {
        private const int BakeSize = 64;
        public const string LocalAvatarFileName = "local_avatar.png";

        private static readonly Dictionary<long, Texture2D> ProceduralCache =
            new Dictionary<long, Texture2D>(32);
        /// <summary>Custom textures keyed by lowercased player name.</summary>
        private static readonly Dictionary<string, Texture2D> CustomByName =
            new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static Texture2D _localCustom;
        private static Texture2D _pixel;

        private static Texture2D Pixel
        {
            get
            {
                if (_pixel != null)
                    return _pixel;
                try
                {
                    if (Texture2D.whiteTexture != null)
                    {
                        _pixel = Texture2D.whiteTexture;
                        return _pixel;
                    }
                }
                catch { /* fall through */ }

                _pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _pixel.SetPixel(0, 0, Color.white);
                _pixel.Apply(false, false);
                _pixel.filterMode = FilterMode.Point;
                _pixel.wrapMode = TextureWrapMode.Clamp;
                _pixel.hideFlags = HideFlags.HideAndDontSave;
                return _pixel;
            }
        }

        public static int Hash(string name) => AvatarSpec.HashName(name);

        public static Color Primary(int hash)
        {
            uint u = unchecked((uint)hash);
            float hue = ((u >> 8) & 0xFFu) / 255f;
            float sat = 0.50f + ((u >> 16) & 0x3Fu) / 255f * 0.40f;
            float val = 0.60f + ((u >> 2) & 0x3Fu) / 255f * 0.35f;
            return Color.HSVToRGB(hue, sat, val);
        }

        public static Color Secondary(int hash)
        {
            uint u = unchecked((uint)hash);
            float hue = (((u >> 8) + 90u) & 0xFFu) / 255f;
            return Color.HSVToRGB(hue, 0.40f, 0.40f);
        }

        public static string Monogram(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "?";
            string n = name.Trim();
            if (n.StartsWith("BOT ", StringComparison.OrdinalIgnoreCase) && n.Length > 4)
                n = n.Substring(4).Trim();
            if (n.Length == 0)
                return "?";
            int sp = n.IndexOf(' ');
            if (sp > 0 && sp + 1 < n.Length)
                return ("" + char.ToUpperInvariant(n[0]) + char.ToUpperInvariant(n[sp + 1]));
            if (n.Length == 1)
                return char.ToUpperInvariant(n[0]).ToString();
            return ("" + char.ToUpperInvariant(n[0]) + char.ToUpperInvariant(n[1]));
        }

        /// <summary>
        /// Load <c>local_avatar.png</c> staged by the client and bind it to the
        /// local player name. Safe to call every session / tablist refresh.
        /// </summary>
        public static void LoadLocalCustomAvatar(string playerName)
        {
            if (_localCustom != null)
            {
                if (!string.IsNullOrEmpty(playerName))
                    CustomByName[playerName] = _localCustom;
                return;
            }

            string[] candidates =
            {
                Path.Combine(GamePaths.DataDir, LocalAvatarFileName),
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NMSLBattlefield", LocalAvatarFileName),
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                Texture2D tex = TryLoadPng(candidates[i]);
                if (tex == null)
                    continue;
                _localCustom = tex;
                if (!string.IsNullOrEmpty(playerName))
                    CustomByName[playerName] = tex;
                NmslPlugin.Log.LogInfo("Loaded custom avatar from " + candidates[i]
                    + " (" + tex.width + "x" + tex.height + ").");
                return;
            }
            // Keep retrying until the file appears (launch race with client staging).
        }

        /// <summary>Register a custom PNG for any player name (peers later).</summary>
        public static void RegisterCustom(string playerName, Texture2D tex)
        {
            if (string.IsNullOrEmpty(playerName) || tex == null)
                return;
            CustomByName[playerName] = tex;
        }

        public static bool TryGetCustom(string playerName, out Texture2D tex)
        {
            tex = null;
            if (string.IsNullOrEmpty(playerName))
                return false;
            return CustomByName.TryGetValue(playerName, out tex) && tex != null;
        }

        public static void DrawImgui(Rect rect, string name, GUIStyle monoStyle)
        {
            DrawImgui(rect, name, AvatarSpec.Default, monoStyle);
        }

        public static void DrawImgui(Rect rect, string name, AvatarSpec avatar, GUIStyle monoStyle)
        {
            if (rect.width < 1f || rect.height < 1f)
                return;

            Color prev = GUI.color;
            GUI.color = Color.white;

            Texture2D custom;
            if (TryGetCustom(name, out custom) || (avatar.HasCustomImage && TryGetCustom(name, out custom)))
            {
                // Scale-to-fill, keep aspect, no monogram overlay on photo avatars.
                GUI.DrawTexture(rect, custom, ScaleMode.ScaleAndCrop, true);
                GUI.color = prev;
                return;
            }

            // Retry load (client may stage the file after the mod starts).
            LoadLocalCustomAvatar(name);
            if (TryGetCustom(name, out custom))
            {
                GUI.DrawTexture(rect, custom, ScaleMode.ScaleAndCrop, true);
                GUI.color = prev;
                return;
            }

            int h = avatar.EffectiveSeed(name);
            byte style = avatar.Clamped().Style;
            Texture2D baked = GetBaked(h, style);
            if (baked != null)
                GUI.DrawTexture(rect, baked, ScaleMode.StretchToFill, true);
            else
            {
                Color p = Primary(h);
                Color s = Secondary(h ^ (style * 9973));
                GUI.color = s;
                GUI.DrawTexture(rect, Pixel, ScaleMode.StretchToFill, true);
                float inset = Mathf.Max(2f, rect.width * 0.08f);
                var inner = new Rect(rect.x + inset, rect.y + inset,
                    rect.width - inset * 2f, rect.height - inset * 2f);
                GUI.color = p;
                GUI.DrawTexture(inner, Pixel, ScaleMode.StretchToFill, true);
            }
            GUI.color = prev;

            if (monoStyle != null)
            {
                string mono = Monogram(name);
                var prevBg = monoStyle.normal.background;
                var prevC = monoStyle.normal.textColor;
                var prevAlign = monoStyle.alignment;
                var prevSize = monoStyle.fontSize;
                var prevFs = monoStyle.fontStyle;
                monoStyle.normal.background = null;
                monoStyle.normal.textColor = Color.white;
                monoStyle.alignment = TextAnchor.MiddleCenter;
                monoStyle.fontStyle = FontStyle.Bold;
                monoStyle.fontSize = Mathf.Max(12, (int)(rect.height * 0.38f));
                GUI.Label(rect, mono, monoStyle);
                monoStyle.normal.background = prevBg;
                monoStyle.normal.textColor = prevC;
                monoStyle.alignment = prevAlign;
                monoStyle.fontSize = prevSize;
                monoStyle.fontStyle = prevFs;
            }
        }

        private static Texture2D TryLoadPng(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return null;
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes == null || bytes.Length < 8)
                    return null;
                // PNG magic
                if (bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47)
                    return null;
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.hideFlags = HideFlags.HideAndDontSave;
                tex.filterMode = FilterMode.Bilinear;
                tex.wrapMode = TextureWrapMode.Clamp;
                // Unity 2018+ moved LoadImage to ImageConversion.
                if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: false))
                {
                    UnityEngine.Object.Destroy(tex);
                    return null;
                }
                return tex;
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogWarning("avatar PNG load failed (" + path + "): " + ex.Message);
                return null;
            }
        }

        private static long CacheKey(int seed, byte style)
        {
            return ((long)(uint)seed << 8) | style;
        }

        private static Texture2D GetBaked(int seed, byte style)
        {
            long key = CacheKey(seed, style);
            Texture2D tex;
            if (ProceduralCache.TryGetValue(key, out tex) && tex != null)
                return tex;
            try
            {
                tex = Bake(seed, style, BakeSize);
                if (tex != null)
                    ProceduralCache[key] = tex;
                return tex;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Bake procedural art. Logical coords are top-down; Unity SetPixels is
        /// bottom-up so every write goes through <see cref="Pix"/>.
        /// </summary>
        private static Texture2D Bake(int seed, byte style, int n)
        {
            Color p = Primary(seed);
            Color s = Secondary(seed ^ (style * 9973));
            var pixels = new Color[n * n];

            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color(s.r, s.g, s.b, 0.95f);

            int inset = Mathf.Max(1, (int)(n * 0.08f));
            FillRectTopDown(pixels, n, inset, inset, n - inset * 2, n - inset * 2, p);

            int ix0 = inset;
            int iy0 = inset; // top-down
            int iw = n - inset * 2;
            int ih = n - inset * 2;

            switch (style % 8)
            {
                case 0:
                default:
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.55f + ((seed >> 20) & 7) * 0.03f, 0.12f);
                    break;
                case 1:
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.25f, 0.1f);
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.7f, 0.1f);
                    break;
                case 2:
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.5f, 0.22f);
                    break;
                case 3:
                {
                    Color c = new Color(s.r * 1.15f, s.g * 1.15f, s.b * 1.15f, 0.9f);
                    int bw = Mathf.Max(1, (int)(iw * 0.18f));
                    FillRectTopDown(pixels, n, ix0, iy0, bw, ih, c);
                    break;
                }
                case 4:
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.15f, 0.08f);
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.85f, 0.08f);
                    break;
                case 5:
                {
                    // Accent chip — top-right in logical (top-down) space.
                    int chip = Mathf.Max(1, (int)(iw * 0.28f));
                    FillRectTopDown(pixels, n, ix0 + iw - chip, iy0, chip, chip,
                        new Color(s.r, s.g, s.b, 0.95f));
                    break;
                }
                case 6:
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.4f, 0.08f);
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.55f, 0.08f);
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.7f, 0.08f);
                    break;
                case 7:
                    FillRectTopDown(pixels, n, ix0, iy0, iw, Mathf.Max(1, ih / 2),
                        new Color(1f, 1f, 1f, 0.18f));
                    FillBar(pixels, n, ix0, iy0, iw, ih, s, 0.62f, 0.14f);
                    break;
            }

            // Soft highlight along the top edge (logical top).
            int hiH = Mathf.Max(1, (int)(ih * 0.28f));
            for (int ty = iy0; ty < iy0 + hiH; ty++)
            {
                for (int tx = ix0; tx < ix0 + iw; tx++)
                {
                    int i = Pix(n, tx, ty);
                    pixels[i] = Color.Lerp(pixels[i], Color.white, 0.10f);
                }
            }

            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }

        private static void FillBar(Color[] px, int n, int ix, int iy, int iw, int ih,
            Color s, float yFrac, float hFrac)
        {
            int barH = Mathf.Max(1, (int)(ih * hFrac));
            int barY = iy + (int)(ih * yFrac);
            Color c = new Color(
                Mathf.Min(1f, s.r * 1.2f),
                Mathf.Min(1f, s.g * 1.2f),
                Mathf.Min(1f, s.b * 1.2f),
                0.85f);
            FillRectTopDown(px, n, ix, barY, iw, barH, c);
        }

        /// <summary>Fill a rect in top-down logical coords into a bottom-up pixel buffer.</summary>
        private static void FillRectTopDown(Color[] px, int n, int x0, int yTop, int w, int h, Color c)
        {
            int x1 = Mathf.Min(n, x0 + w);
            int y1 = Mathf.Min(n, yTop + h);
            x0 = Mathf.Max(0, x0);
            yTop = Mathf.Max(0, yTop);
            for (int ty = yTop; ty < y1; ty++)
            {
                for (int tx = x0; tx < x1; tx++)
                    px[Pix(n, tx, ty)] = c;
            }
        }

        /// <summary>Map top-down (x, yTop) → SetPixels index (y=0 is bottom).</summary>
        private static int Pix(int n, int x, int yTop)
        {
            int y = n - 1 - yTop;
            if (y < 0) y = 0;
            if (y >= n) y = n - 1;
            if (x < 0) x = 0;
            if (x >= n) x = n - 1;
            return y * n + x;
        }
    }
}
