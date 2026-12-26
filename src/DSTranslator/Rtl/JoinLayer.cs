using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace DSTranslator
{
    static class JoinLayer
    {
        const string Front = "DSTranslator front";
        static readonly Dictionary<IntPtr, TMP_Text> labels = new Dictionary<IntPtr, TMP_Text>();
        static readonly Dictionary<IntPtr, Material> materials = new Dictionary<IntPtr, Material>();


        // Every layer ever created, so that none can stay on screen after its label stops being RTL.
        static readonly Dictionary<IntPtr, (Transform Layer, TMP_Text Owner)> layers =
            new Dictionary<IntPtr, (Transform, TMP_Text)>();

        public static void Track(TMP_Text label) => labels[label.Pointer] = label;

        public static void Forget(TMP_Text label)
        {
            if (labels.Remove(label.Pointer)) Hide(label);
        }

        public static void Clear()
        {
            foreach (var label in labels.Values)
                if (label != null) Hide(label);
            labels.Clear();
            foreach (var pair in layers.Values) Remove(pair.Layer);
            layers.Clear();
            foreach (var material in materials.Values)
                if (material != null) UnityEngine.Object.Destroy(material);
            materials.Clear();
        }

        // Hiding is not enough. A CanvasRenderer without a Graphic keeps its mesh when it is switched
        // off, and the letters could linger on screen after their window had closed.
        static void Remove(Transform layer)
        {
            if (layer == null) return;
            var renderer = layer.GetComponent<CanvasRenderer>();
            if (renderer != null) renderer.Clear();
            layer.name = "DSTranslator removed"; // Find must not return it before it is gone
            layer.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(layer.gameObject);
        }

        static void Hide(TMP_Text label)
        {
            var parent = label.transform;
            for (int i = 0; i < parent.childCount; i++)
                Remove(parent.GetChild(i).Find(Front));
        }

        public static void Update()
        {
            Sweep();
            List<IntPtr> dead = null;
            foreach (var pair in labels)
            {
                var label = pair.Value;
                if (label == null) { (dead ?? (dead = new List<IntPtr>())).Add(pair.Key); continue; }
                if (!label.isActiveAndEnabled || !label.isRightToLeftText || label.textInfo == null || label.textInfo.characterCount == 0)
                {
                    Hide(label);
                    continue;
                }
                var parent = label.transform;
                for (int i = 0; i < parent.childCount; i++)
                {
                    var sub = parent.GetChild(i).GetComponent<TMP_SubMeshUI>();
                    if (sub != null) Draw(sub, label);
                }
            }
            if (dead != null)
                foreach (var key in dead) labels.Remove(key);
        }

        // F8, for bug reports: lists everything drawn with an Arabic/Hebrew atlas.
        public static void Report(Action<object> log, bool failed)
        {
            log("F8: language " + I2.Loc.LocalizationManager.CurrentLanguage
                + " | outline layer " + (failed ? "stopped after an error" : "running"));
            foreach (var renderer in Resources.FindObjectsOfTypeAll<CanvasRenderer>())
            {
                if (renderer == null) continue;
                var material = renderer.materialCount == 0 ? null : renderer.GetMaterial(0);
                var texture = material == null ? null : material.mainTexture;
                bool front = renderer.name == Front;
                if (!front && (texture == null || texture.name != "DSTranslator rtl")) continue;
                var path = renderer.name;
                for (var p = renderer.transform.parent; p != null; p = p.parent) path = p.name + "/" + path;
                var components = "";
                foreach (var component in renderer.GetComponents<Component>())
                    components += component.GetIl2CppType().Name + " ";
                var label = renderer.GetComponentInParent<TMP_Text>();
                log("F8: " + path + " | " + components + "| active " + renderer.gameObject.activeInHierarchy
                    + " | mesh " + (renderer.GetMesh() != null) + " | alpha " + renderer.GetColor().a
                    + " | cull " + renderer.cull + " | scale " + renderer.transform.lossyScale.x
                    + (label == null ? " | no label" : " | rtl " + label.isRightToLeftText
                        + " | enabled " + label.enabled + " | chars " + label.textInfo?.characterCount
                        + " | visible " + label.maxVisibleCharacters
                        + " | label alpha " + label.color.a + "/" + label.canvasRenderer.GetColor().a
                        + " | align " + label.verticalAlignment + " | size " + label.fontSize
                        + " | rect " + label.rectTransform.rect.ToString()
                        + " | text y " + label.textBounds.min.y + ".." + label.textBounds.max.y
                        + " | " + label.text));
            }
        }

        static void Sweep()
        {
            List<IntPtr> gone = null;
            foreach (var pair in layers)
            {
                var (layer, owner) = pair.Value;
                // Also catches windows closed by the game, whether or not the label is still tracked.
                if (layer != null && owner != null && owner.isRightToLeftText && owner.isActiveAndEnabled
                    && layer.parent != null && layer.parent.gameObject.activeInHierarchy) continue;
                Remove(layer);
                (gone ?? (gone = new List<IntPtr>())).Add(pair.Key);
            }
            if (gone != null)
                foreach (var key in gone) layers.Remove(key);
        }

        static void Draw(TMP_SubMeshUI sub, TMP_Text owner)
        {
            var child = sub.transform.Find(Front);
            var font = sub.fontAsset;
            var source = sub.canvasRenderer.materialCount > 0 ? sub.canvasRenderer.GetMaterial(0) : null;
            bool needed = sub.isActiveAndEnabled && font != null && font.name.EndsWith(" rtl")
                && sub.mesh != null && sub.canvasRenderer.GetMesh() != null && source != null && source.HasProperty("_OutlineWidth");
            float around = 1f; // everything that fades the text besides its vertex colors
            for (var p = owner.transform; p != null; p = p.parent)
            {
                var group = p.GetComponent<CanvasGroup>();
                if (group == null) continue;
                around *= group.alpha;
                if (group.ignoreParentGroups) break;
            }
            around *= sub.canvasRenderer.GetColor().a;
            if (source != null && source.HasProperty("_FaceColor")) around *= source.GetColor("_FaceColor").a;
            float opacity = owner.color.a * around;
            // Outlined text keeps the same layers at any opacity: it may pulse ("Press F to start"),
            // and dropping the second layer or cutting the quads then makes the outline flicker.
            bool outlined = source != null && source.HasProperty("_OutlineWidth") && source.GetFloat("_OutlineWidth") > 0f;
            if (!outlined && opacity < 0.99f)
            {
                if (sub.enabled) FadedJoins.Trim(sub, message => Plugin.Warn(message.ToString()));
                needed = false;
            }
            if (needed)
            {
                float width = source.GetFloat("_OutlineWidth");
                bool underlay = source.IsKeywordEnabled("UNDERLAY_ON") || source.IsKeywordEnabled("UNDERLAY_INNER");
                needed = width > 0f || underlay;
            }
            if (!needed)
            {
                Remove(child);
                return;
            }
            if (child == null)
            {
                child = Create(sub.transform);
                layers[child.Pointer] = (child, owner);
            }
            child.gameObject.SetActive(true);
            var renderer = child.GetComponent<CanvasRenderer>();
            var material = Plain(source);
            // The material is copied once, so follow later changes of the face color.
            if (source.HasProperty("_FaceColor")) material.SetColor("_FaceColor", source.GetColor("_FaceColor"));
            renderer.materialCount = 1;
            renderer.SetMaterial(material, 0);
            renderer.SetTexture(material.mainTexture);
            // The faces here lie over the same faces below, so on their own they would hardly fade
            // while the outline around them does: a pulsing text seemed to flash only its outline.
            // This layer therefore fades much faster. It changes smoothly, so nothing flickers.
            float shown = Mathf.Clamp01(around * VertexAlpha(sub.mesh));
            var color = sub.canvasRenderer.GetColor();
            color.a *= shown * shown;
            renderer.SetColor(color);
            // Clipping switches a renderer off without touching its children: without this the
            // faces could stay on screen after the text under them is gone.
            renderer.cull = sub.canvasRenderer.cull;
            renderer.SetMesh(sub.mesh);
        }

        // The strongest letter, whatever animates it: a tween, an Animator or Text Animator.
        static float VertexAlpha(Mesh mesh)
        {
            var colors = mesh.colors32;
            byte most = 0;
            for (int i = 0; i < colors.Length; i++)
                if (colors[i].a > most) most = colors[i].a;
            return most / 255f;
        }

        static Transform Create(Transform parent)
        {
            var item = new GameObject(Front);
            item.layer = parent.gameObject.layer;
            var rect = item.AddComponent<RectTransform>();
            item.AddComponent<CanvasRenderer>();
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            rect.pivot = parent.GetComponent<RectTransform>().pivot;
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
            return rect;
        }

        static Material Plain(Material source)
        {
            if (materials.TryGetValue(source.Pointer, out var material) && material != null) return material;
            material = new Material(source);
            material.SetFloat("_FaceDilate", source.GetFloat("_FaceDilate") - source.GetFloat("_OutlineWidth"));
            material.SetFloat("_OutlineWidth", 0f);
            material.DisableKeyword("OUTLINE_ON");
            material.DisableKeyword("UNDERLAY_ON");
            material.DisableKeyword("UNDERLAY_INNER");
            material.DisableKeyword("GLOW_ON");
            material.hideFlags = HideFlags.HideAndDontSave;
            materials[source.Pointer] = material;
            return material;
        }
    }
}
