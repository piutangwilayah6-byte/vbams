using CardboardXR.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CardboardXR.Demos.Labels
{
    // Floating 3D object label rendered with CardboardXR's M3 UI kit.
    // Large, high-contrast text tuned for iPhone 11's 1792x828 LCD through Cardboard lenses,
    // yaw-only billboard (stays upright), positioned slightly above the object with a small
    // dot & stem pointing down to the anchored point.
    public sealed class LabelCardView : MonoBehaviour
    {
        const float k_VerticalOffsetMeters = 0.16f;
        const float k_DotDiameterMeters = 0.022f;
        const float k_StemWidthMeters = 0.0045f;

        RectTransform m_CanvasRect;
        CanvasGroup m_Group;
        TMP_Text m_TitleText;
        Image m_Background;
        GameObject m_Dot;
        GameObject m_Stem;
        Renderer m_DotRenderer;
        Renderer m_StemRenderer;
        Material m_MarkerMaterial;
        string m_CurrentText;
        float m_CurrentAlpha = -1f;

        public static LabelCardView Create(Transform parent, int id, Material sharedMarkerMaterial)
        {
            var root = new GameObject($"LabelCard_{id}");
            root.transform.SetParent(parent, false);
            var view = root.AddComponent<LabelCardView>();
            view.Initialize(sharedMarkerMaterial);
            return view;
        }

        void Initialize(Material sharedMarkerMaterial)
        {
            m_MarkerMaterial = sharedMarkerMaterial;

            // High-contrast dark pill background with large white label text (readable on iPhone 11 LCD).
            var bgColor = new Color(0.05f, 0.08f, 0.13f, 0.94f);
            m_CanvasRect = M3.Canvas("Label Canvas", transform, new Vector2(360f, 92f), 1.6f, bgColor, M3Theme.k_ShapeLarge);
            m_CanvasRect.localPosition = new Vector3(0f, k_VerticalOffsetMeters, 0f);
            m_Background = m_CanvasRect.GetComponent<Image>();

            // Disable M3Fade so LabelTracker owns the exact 8s TTL fade curve cleanly.
            if (m_CanvasRect.TryGetComponent<M3Fade>(out var fade))
                fade.enabled = false;

            m_Group = m_CanvasRect.GetComponent<CanvasGroup>();
            if (m_Group == null)
                m_Group = m_CanvasRect.gameObject.AddComponent<CanvasGroup>();
            m_Group.interactable = false;
            m_Group.blocksRaycasts = false;

            // Accent bar on left edge for visual contrast against bright rooms.
            M3.Surface("Accent", m_CanvasRect, new Vector2(-162f, 0f), new Vector2(10f, 56f),
                new Color(0.32f, 0.78f, 1f, 1f), 5f);

            m_TitleText = M3.Text("Name", m_CanvasRect, "", M3Theme.Type.HeadlineSmall,
                new Vector2(8f, 0f), new Vector2(316f, 76f), Color.white, TextAlignmentOptions.Center);
            m_TitleText.fontStyle = FontStyles.Bold;
            m_TitleText.fontSize = 36f;

            // Small dot at the anchored object point.
            m_Dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            m_Dot.name = "AnchorDot";
            m_Dot.transform.SetParent(transform, false);
            m_Dot.transform.localPosition = Vector3.zero;
            m_Dot.transform.localScale = Vector3.one * k_DotDiameterMeters;
            if (m_Dot.TryGetComponent<Collider>(out var dotCollider))
                Destroy(dotCollider);
            m_DotRenderer = m_Dot.GetComponent<Renderer>();
            if (m_MarkerMaterial != null)
                m_DotRenderer.sharedMaterial = m_MarkerMaterial;

            // Thin vertical stem connecting the anchor dot to the floating label card.
            m_Stem = GameObject.CreatePrimitive(PrimitiveType.Cube);
            m_Stem.name = "AnchorStem";
            m_Stem.transform.SetParent(transform, false);
            m_Stem.transform.localPosition = new Vector3(0f, k_VerticalOffsetMeters * 0.45f, 0f);
            m_Stem.transform.localScale = new Vector3(k_StemWidthMeters, k_VerticalOffsetMeters * 0.8f, k_StemWidthMeters);
            if (m_Stem.TryGetComponent<Collider>(out var stemCollider))
                Destroy(stemCollider);
            m_StemRenderer = m_Stem.GetComponent<Renderer>();
            if (m_MarkerMaterial != null)
                m_StemRenderer.sharedMaterial = m_MarkerMaterial;
        }

        public void UpdateView(string nameId, Vector3 worldPosition, Vector3 headPosition, float alpha, bool highlighted)
        {
            transform.position = worldPosition;
            m_CanvasRect.rotation = LabelGeometry.YawBillboardRotation(m_CanvasRect.position, headPosition);

            // Scale gently with distance so text stays readable between 0.5m and 4.0m.
            var dist = Mathf.Clamp(Vector3.Distance(headPosition, worldPosition), 0.6f, 4.0f);
            var scaleFactor = Mathf.Lerp(0.75f, 1.35f, (dist - 0.6f) / 3.4f);
            m_CanvasRect.localScale = Vector3.one * (0.0011f * scaleFactor);

            if (m_CurrentText != nameId)
            {
                m_CurrentText = nameId;
                m_TitleText.text = nameId;
            }

            if (m_Background != null)
            {
                m_Background.color = highlighted
                    ? new Color(0.08f, 0.28f, 0.48f, 0.96f)
                    : new Color(0.05f, 0.08f, 0.13f, 0.94f);
            }

            if (Mathf.Abs(alpha - m_CurrentAlpha) > 0.01f)
            {
                m_CurrentAlpha = alpha;
                m_Group.alpha = alpha;
                var visible = alpha > 0.02f;
                if (m_Dot.activeSelf != visible)
                    m_Dot.SetActive(visible);
                if (m_Stem.activeSelf != visible)
                    m_Stem.SetActive(visible);
            }
        }
    }
}
