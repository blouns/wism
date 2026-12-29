using UnityEngine;
using UnityEngine.UI;

namespace Assets.Scripts.UI
{
    // The ornamental plus in Yoster closes up at ledger sizes. Leave text, spacing,
    // wrapping and the font asset intact. Replace just its quad with two strokes.
    [RequireComponent(typeof(Text)), DisallowMultipleComponent]
    public sealed class ReadablePlus : BaseMeshEffect
    {
        private readonly UIVertex[] stroke = new UIVertex[4];

        public override void ModifyMesh(VertexHelper mesh)
        {
            if (!IsActive() || !(graphic is Text label) || label.font == null ||
                label.font.name != "yoster" || !label.text.Contains("+")) return;

            int size = label.resizeTextForBestFit ? label.cachedTextGenerator.fontSizeUsedForBestFit
                : Mathf.RoundToInt(label.fontSize * label.pixelsPerUnit);
            if (!label.font.GetCharacterInfo('+', out var glyph, size, label.fontStyle)) return;

            var center = (glyph.uvTopLeft + glyph.uvBottomRight) * 0.5f;
            // Sample inside the solid top arm, away from the small hollow center.
            var ink = Vector2.Lerp(center, (glyph.uvTopLeft + glyph.uvTopRight) * 0.5f, 0.55f);
            int end = mesh.currentVertCount;
            for (int start = 0; start + 3 < end; start += 4)
            {
                UIVertex first = default, opposite = default;
                mesh.PopulateUIVertex(ref first, start);
                mesh.PopulateUIVertex(ref opposite, start + 2);
                if ((Vector2)(first.uv0 + opposite.uv0) * 0.5f != center) continue;

                var pivot = (first.position + opposite.position) * 0.5f;
                var span = opposite.position - first.position;
                float radius = 0.36f * Mathf.Min(Mathf.Abs(span.x), Mathf.Abs(span.y));
                if (radius <= 0) continue;
                float halfWidth = radius * 0.22f;
                for (int i = 0; i < 4; i++)
                {
                    UIVertex v = default;
                    mesh.PopulateUIVertex(ref v, start + i);
                    float x = Mathf.Sign(v.position.x - pivot.x);
                    float y = Mathf.Sign(v.position.y - pivot.y);
                    v.uv0 = ink;
                    v.position = pivot + new Vector3(x * radius, y * halfWidth);
                    mesh.SetUIVertex(v, start + i);
                    v.position = pivot + new Vector3(x * halfWidth, y * radius);
                    stroke[i] = v;
                }
                mesh.AddUIVertexQuad(stroke);
            }
        }
    }
}
