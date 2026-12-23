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


        public static void Track(TMP_Text label) => labels[label.Pointer] = label;

        public static void Update()
        {
            List<IntPtr> dead = null;
            foreach (var pair in labels)
            {
                var label = pair.Value;
                if (label == null) { (dead ?? (dead = new List<IntPtr>())).Add(pair.Key); continue; }
                if (!label.isActiveAndEnabled) continue;
                var parent = label.transform;
                for (int i = 0; i < parent.childCount; i++)
                {
                    var sub = parent.GetChild(i).GetComponent<TMP_SubMeshUI>();
                    if (sub != null) Draw(sub);
                }
            }
            if (dead != null)
                foreach (var key in dead) labels.Remove(key);
        }

        static void Draw(TMP_SubMeshUI sub)
        {
            var child = sub.transform.Find(Front);
            var font = sub.fontAsset;
            var source = sub.canvasRenderer.materialCount > 0 ? sub.canvasRenderer.GetMaterial(0) : null;
            bool needed = sub.enabled && font != null && font.name.EndsWith(" rtl")
                && sub.mesh != null && source != null && source.HasProperty("_OutlineWidth");
            if (needed)
            {
                float width = source.GetFloat("_OutlineWidth");
                bool underlay = source.IsKeywordEnabled("UNDERLAY_ON") || source.IsKeywordEnabled("UNDERLAY_INNER");
                needed = width > 0f || underlay;
            }
            if (!needed)
            {
                if (child != null) child.gameObject.SetActive(false);
                return;
            }
            if (child == null) child = Create(sub.transform);
            child.gameObject.SetActive(true);
            var renderer = child.GetComponent<CanvasRenderer>();
            var material = Plain(source);
            renderer.materialCount = 1;
            renderer.SetMaterial(material, 0);
            renderer.SetTexture(material.mainTexture);
            renderer.SetColor(sub.canvasRenderer.GetColor());
            renderer.SetMesh(sub.mesh);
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
