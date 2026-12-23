using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace DSTranslator
{
    static class Textures
    {
        const string Own = "DSTranslator";
        static string root, dumpFolder, language;
        static float next;
        static bool enabled = true, stale = true;

        class Source { public string File; public DateTime Stamp; }

        static readonly Dictionary<int, string> known = new Dictionary<int, string>();
        static readonly Dictionary<int, Source> applied = new Dictionary<int, Source>();
        static readonly Dictionary<int, byte[]> originals = new Dictionary<int, byte[]>();
        static readonly HashSet<string> warned = new HashSet<string>();
        static readonly Queue<Texture2D> queue = new Queue<Texture2D>();
        static Dictionary<string, Source> files = new Dictionary<string, Source>();
        static readonly Regex Id = new Regex("^[0-9A-Fa-f]{8}$");

        public static void Init(string path)
        {
            root = path;
            dumpFolder = Path.Combine(path, LanguageFolders.Dump);
            try { Directory.CreateDirectory(root); }
            catch (Exception e) { Plugin.Warn("Текстуры: " + e.Message); }
        }

        static void Check(Texture2D texture)
        {
            try { Update(texture); }
            catch (Exception e)
            {
                if (warned.Add(e.Message)) Plugin.Warn("Текстуры: " + e);
            }
        }

        public static void SetLanguage(string name)
        {
            language = name;
            Reload();
        }

        public static void Reload()
        {
            stale = true;
            next = 0;
        }

        public static void ScanSoon() => next = 0;

        public static void Frame(bool translate, bool live)
        {
            try
            {
                if (translate != enabled)
                {
                    enabled = translate;
                    Reload();
                }
                if (Time.unscaledTime >= next)
                {
                    next = Time.unscaledTime + 1f;
                    if (live || stale) ReadFolder();
                    if (files.Count > 0 || applied.Count > 0) Scan(false);
                }
                var clock = Stopwatch.StartNew();
                while (queue.Count > 0 && clock.ElapsedMilliseconds < 8)
                    Dump(queue.Dequeue());
            }
            catch (Exception e)
            {
                next = Time.unscaledTime + 10f;
                Plugin.Warn("Текстуры: " + e);
            }
        }

        public static void DumpLoaded()
        {
            try
            {
                queue.Clear();
                Scan(true);
            }
            catch (Exception e) { Plugin.Warn("Текстуры: " + e); }
        }

        static void ReadFolder()
        {
            stale = false;
            var found = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
            var folder = !enabled || language == null ? null : Path.Combine(root, language);
            if (folder != null && Directory.Exists(folder))
            {
                var all = Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories);
                Array.Sort(all, StringComparer.Ordinal);
                var dump = Path.DirectorySeparatorChar + LanguageFolders.Dump + Path.DirectorySeparatorChar;
                foreach (var file in all)
                {
                    if (file.Substring(folder.Length).IndexOf(dump, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (Id.IsMatch(name))
                        found[name] = new Source { File = file, Stamp = File.GetLastWriteTimeUtc(file) };
                }
            }
            files = found;
        }

        static void Scan(bool dump)
        {
            var all = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Texture2D>());
            var alive = new HashSet<int>();
            for (int i = 0; i < all.Length; i++)
            {
                var texture = all[i] == null ? null : all[i].TryCast<Texture2D>();
                if (texture == null) continue;
                int id = texture.GetInstanceID();
                alive.Add(id);
                if (dump && Identify(texture).Length > 0) queue.Enqueue(texture);
                Check(texture);
            }
            foreach (var id in new List<int>(originals.Keys))
                if (!alive.Contains(id)) { originals.Remove(id); applied.Remove(id); }
        }

        static string Identify(Texture2D texture)
        {
            int id = texture.GetInstanceID();
            if (known.TryGetValue(id, out var index)) return index;
            var name = texture.name ?? "";
            var format = texture.format;
            return known[id] = name.Trim().Length == 0 || name.StartsWith(Own)
                || format == TextureFormat.Alpha8 || format == TextureFormat.R8
                ? "" : Index(name, texture.width, texture.height);
        }

        public static string Index(string name, int width, int height)
        {
            uint hash = 2166136261;
            foreach (var b in Encoding.UTF8.GetBytes(name + "|" + width + "x" + height))
                hash = unchecked((hash ^ b) * 16777619);
            return hash.ToString("X8");
        }

        static void Update(Texture2D texture)
        {
            var index = Identify(texture);
            if (index.Length == 0) return;
            int id = texture.GetInstanceID();
            bool replaced = applied.TryGetValue(id, out var done);
            if (!files.TryGetValue(index, out var source))
            {
                if (!replaced) return;
                ImageConversion.LoadImage(texture, originals[id]);
                applied.Remove(id);
                return;
            }
            var file = source.File;
            var stamp = source.Stamp;
            if (replaced && done.File == file && done.Stamp == stamp) return;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch (IOException) { return; }
            if (!Size(bytes, out var width, out var height) || width <= 0 || height <= 0
                || (long)width * texture.height != (long)height * texture.width)
            {
                if (warned.Add(file + stamp.Ticks))
                    Plugin.Warn("Текстуры: " + Path.GetFileName(file) + " должен быть PNG с пропорциями "
                        + texture.width + "x" + texture.height + " / must be a PNG with that aspect ratio");
                return;
            }
            if (width != texture.width || height != texture.height)
            {
                bytes = Resize(bytes, texture.width, texture.height);
                if (bytes == null)
                {
                    if (warned.Add(file + stamp.Ticks))
                        Plugin.Warn("Текстуры: не удалось прочитать / could not read " + Path.GetFileName(file));
                    return;
                }
            }
            if (!originals.ContainsKey(id)) originals[id] = Png(texture, texture.width, texture.height);
            applied[id] = source;
            if (!ImageConversion.LoadImage(texture, bytes))
                Plugin.Warn("Текстуры: не удалось заменить / could not replace " + Path.GetFileName(file));
        }

        static bool Size(byte[] png, out int width, out int height)
        {
            width = height = 0;
            if (png.Length < 24 || png[0] != 0x89 || png[1] != 'P' || png[2] != 'N' || png[3] != 'G') return false;
            width = png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19];
            height = png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23];
            return true;
        }

        static byte[] Resize(byte[] png, int width, int height)
        {
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            try
            {
                source.name = Own + " source";
                if (!ImageConversion.LoadImage(source, png)) return null;
                source.filterMode = FilterMode.Trilinear;
                source.wrapMode = TextureWrapMode.Clamp;
                return Png(source, width, height);
            }
            finally { UnityEngine.Object.Destroy(source); }
        }

        static byte[] Png(Texture2D texture, int width, int height)
        {
            RenderTexture buffer = null;
            Texture2D copy = null;
            var previous = RenderTexture.active;
            try
            {
                buffer = RenderTexture.GetTemporary(width, height, 0);
                Graphics.Blit(texture, buffer);
                RenderTexture.active = buffer;
                copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
                copy.name = Own + " copy";
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                copy.Apply();
                byte[] png = ImageConversion.EncodeToPNG(copy);
                return png;
            }
            finally
            {
                RenderTexture.active = previous;
                if (buffer != null) RenderTexture.ReleaseTemporary(buffer);
                if (copy != null) UnityEngine.Object.Destroy(copy);
            }
        }

        static void Dump(Texture2D texture)
        {
            if (texture == null) return;
            try
            {
                var path = Path.Combine(dumpFolder, Identify(texture) + ".png");
                if (File.Exists(path)) return;
                Directory.CreateDirectory(dumpFolder);
                File.WriteAllBytes(path, originals.TryGetValue(texture.GetInstanceID(), out var original)
                    ? original : Png(texture, texture.width, texture.height));
            }
            catch (Exception e) { Plugin.Warn("Текстуры: " + texture.name + ": " + e.Message); }
        }
    }
}
