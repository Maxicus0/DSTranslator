using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx.Logging;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;

namespace DSTranslator
{
    static class Fonts
    {
        static readonly HashSet<int> seen = new HashSet<int>();
        public static ManualLogSource Log;
        static readonly List<TMP_FontAsset> loaded = new List<TMP_FontAsset>();

        public static void Remember(TMP_FontAsset font)
        {
            if (font != null && !loaded.Contains(font)) loaded.Add(font);
        }

        public static void Share()
        {
            var global = TMP_Settings.fallbackFontAssets;
            if (global == null) return;
            loaded.RemoveAll(font => font == null);
            foreach (var font in loaded)
                if (!global.Contains(font)) global.Add(font);
        }

        public static void Apply(TMP_Text label)
        {
            try
            {
                var original = label.font;
                if (original == null || !seen.Add(original.GetInstanceID())) return;
                var name = original.name;
                var folder = name;
                foreach (var c in Path.GetInvalidFileNameChars()) folder = folder.Replace(c, '_');
                folder = Path.Combine(BepInEx.Paths.PluginPath, "DSTranslator_Fonts", folder);
                foreach (var atlas in new[] { "cyr", "rtl" })
                {
                    var file = Path.Combine(folder, atlas);
                    if (!File.Exists(file + ".png") || !File.Exists(file + ".txt"))
                    {
                        Log.LogWarning("Нет атласа " + atlas + " для шрифта " + name);
                        continue;
                    }
                    var replacement = Load(original, folder, atlas);
                    if (atlas == "rtl") typeof(TMP_FontAsset).GetProperty("boldSpacing")?.SetValue(replacement, 0f);
                    seen.Add(replacement.GetInstanceID());
                    var table = original.fallbackFontAssetTable;
                    if (table == null)
                        original.fallbackFontAssetTable = table =
                            new Il2CppSystem.Collections.Generic.List<TMP_FontAsset>();
                    table.Insert(0, replacement);
                    Remember(replacement);
                    Share();
                }
            }
            catch (Exception e) { Log.LogError("Шрифт: " + e); }
        }

        static TMP_FontAsset Load(TMP_FontAsset original, string folder, string atlas)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            ImageConversion.LoadImage(texture, File.ReadAllBytes(Path.Combine(folder, atlas + ".png")));

            var font = UnityEngine.Object.Instantiate((UnityEngine.Object)original).Cast<TMP_FontAsset>();
            font.name = original.name + " " + atlas;
            font.atlasPopulationMode = AtlasPopulationMode.Static;
            font.atlasWidth = texture.width;
            font.atlasHeight = texture.height;

            var textures = new Il2CppReferenceArray<Texture2D>(1);
            Il2CppInterop.Runtime.IL2CPP.il2cpp_gc_wbarrier_set_field(textures.Pointer,
                IntPtr.Add(textures.Pointer, 4 * IntPtr.Size), texture.Pointer);
            font.atlasTextures = textures;

            var material = new Material(original.material);
            material.SetTexture("_MainTex", texture);
            material.SetFloat("_TextureWidth", texture.width);
            material.SetFloat("_TextureHeight", texture.height);
            font.material = material;

            var glyphs = new Il2CppSystem.Collections.Generic.List<Glyph>();
            var characters = new Il2CppSystem.Collections.Generic.List<TMP_Character>();
            uint index = 1;
            foreach (var line in File.ReadAllLines(Path.Combine(folder, atlas + ".txt")))
            {
                var p = line.Split(';');
                if (p.Length < 9) continue;
                var rect = new GlyphRect(int.Parse(p[2]), int.Parse(p[3]), int.Parse(p[4]), int.Parse(p[5]));
                var metrics = new GlyphMetrics(int.Parse(p[4]), int.Parse(p[5]), N(p[6]), N(p[7]), N(p[8]));
                var glyph = new Glyph(index++, metrics, rect, 1f, 0);
                glyphs.Add(glyph);
                characters.Add(new TMP_Character(uint.Parse(p[0]), glyph));
            }
            font.glyphTable = glyphs;
            font.characterTable = characters;
            font.fallbackFontAssetTable = new Il2CppSystem.Collections.Generic.List<TMP_FontAsset>();
            font.ReadFontAssetDefinition();

            font.hideFlags = material.hideFlags = texture.hideFlags = HideFlags.HideAndDontSave;
            return font;
        }

        static float N(string s) => float.Parse(s, CultureInfo.InvariantCulture);
    }
}
