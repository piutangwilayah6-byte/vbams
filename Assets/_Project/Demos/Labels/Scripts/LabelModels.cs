using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace CardboardXR.Demos.Labels
{
    public readonly struct LabelDetection
    {
        public readonly string NameId;
        public readonly int YMin;
        public readonly int XMin;
        public readonly int YMax;
        public readonly int XMax;
        public readonly float Confidence;

        public LabelDetection(string nameId, int yMin, int xMin, int yMax, int xMax, float confidence)
        {
            NameId = nameId;
            YMin = yMin;
            XMin = xMin;
            YMax = yMax;
            XMax = xMax;
            Confidence = confidence;
        }
    }

    public sealed class TrackedLabel
    {
        public int Id;
        public string NameId;
        public float Confidence;
        public LabelDetection LastBox;
        public Vector3 TargetPosition;
        public Vector3 SmoothedPosition;
        public bool UsedRaycastHit;
        public float LastUpdatedTime;
        public float CreatedTime;
    }

    public readonly struct ThermalDecision
    {
        public readonly string State;
        public readonly float RenderScale;
        public readonly float ScanIntervalSeconds;
        public readonly bool StopScanning;
        public readonly string UserMessage;

        public ThermalDecision(string state, float renderScale, float scanIntervalSeconds, bool stopScanning, string userMessage)
        {
            State = state;
            RenderScale = renderScale;
            ScanIntervalSeconds = scanIntervalSeconds;
            StopScanning = stopScanning;
            UserMessage = userMessage;
        }
    }

    // Pure-logic parser and strict validator for Gemini structured label JSON:
    // { "labels": [ { "name_id": "Meja", "box_2d": [ymin, xmin, ymax, xmax], "confidence": 0.9 } ] }
    public static class LabelJsonParser
    {
        static readonly string[] k_PersonAliases =
        {
            "orang", "manusia", "person", "people", "human", "man", "woman", "boy", "girl",
            "pria", "wanita", "laki-laki", "perempuan", "anak", "wajah", "face"
        };

        [Serializable]
        sealed class LabelsPayload
        {
            public RawLabelItem[] labels;
        }

        [Serializable]
        sealed class RawLabelItem
        {
            public string name_id;
            public int[] box_2d;
            public float confidence;
        }

        // Extracts the inner JSON text from a Gemini REST generateContent response if wrapped,
        // or parses direct structured label JSON.
        public static List<LabelDetection> ParseAndValidate(string rawJson, float minConfidence = 0.55f, int maxLabels = 5)
        {
            var results = new List<LabelDetection>();
            if (string.IsNullOrWhiteSpace(rawJson) || maxLabels <= 0)
                return results;

            var trimmed = StripCodeFences(rawJson.Trim());
            LabelsPayload payload = null;
            try
            {
                payload = JsonUtility.FromJson<LabelsPayload>(trimmed);
            }
            catch
            {
                return results;
            }

            if (payload?.labels == null || payload.labels.Length == 0)
                return results;

            for (var i = 0; i < payload.labels.Length; i++)
            {
                var item = payload.labels[i];
                if (item == null || item.box_2d == null || item.box_2d.Length != 4)
                    continue;
                if (float.IsNaN(item.confidence) || float.IsInfinity(item.confidence))
                    continue;
                if (item.confidence < minConfidence || item.confidence > 1.0f)
                    continue;

                var yMin = item.box_2d[0];
                var xMin = item.box_2d[1];
                var yMax = item.box_2d[2];
                var xMax = item.box_2d[3];

                // Coordinates must be strictly within 0..1000 and form a positive-area box.
                if (yMin < 0 || xMin < 0 || yMax > 1000 || xMax > 1000)
                    continue;
                if (yMin >= yMax || xMin >= xMax)
                    continue;

                var name = SanitizeLabelName(item.name_id);
                if (string.IsNullOrEmpty(name))
                    continue;

                results.Add(new LabelDetection(name, yMin, xMin, yMax, xMax, item.confidence));
            }

            // Sort strongest confidence first, then keep top maxLabels.
            results.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));
            if (results.Count > maxLabels)
                results.RemoveRange(maxLabels, results.Count - maxLabels);
            return results;
        }

        // Extracts the text field from Gemini REST generateContent JSON response without external JSON libs.
        public static bool TryExtractGenerateContentText(string responseJson, out string text)
        {
            text = null;
            if (string.IsNullOrWhiteSpace(responseJson))
                return false;

            const string marker = "\"text\"";
            var idx = responseJson.IndexOf(marker, StringComparison.Ordinal);
            if (idx < 0)
                return false;

            var colon = responseJson.IndexOf(':', idx + marker.Length);
            if (colon < 0)
                return false;

            var startQuote = responseJson.IndexOf('"', colon + 1);
            if (startQuote < 0)
                return false;

            var sb = new StringBuilder();
            var escaped = false;
            for (var i = startQuote + 1; i < responseJson.Length; i++)
            {
                var c = responseJson[i];
                if (escaped)
                {
                    switch (c)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'u' when i + 4 < responseJson.Length:
                            var hex = responseJson.Substring(i + 1, 4);
                            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                                sb.Append((char)code);
                            i += 4;
                            break;
                        default:
                            sb.Append(c);
                            break;
                    }
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    text = sb.ToString();
                    return true;
                }
                else
                {
                    sb.Append(c);
                }
            }

            return false;
        }

        // Enforces privacy rule FR-13: any person/face label is normalized strictly to "Orang".
        public static string SanitizeLabelName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return string.Empty;

            var clean = rawName.Trim();
            if (clean.Length > 32)
                clean = clean.Substring(0, 32).Trim();

            var lower = clean.ToLowerInvariant();
            for (var i = 0; i < k_PersonAliases.Length; i++)
            {
                if (lower == k_PersonAliases[i] || lower.StartsWith(k_PersonAliases[i] + " ", StringComparison.Ordinal))
                    return "Orang";
            }

            return clean;
        }

        static string StripCodeFences(string text)
        {
            if (!text.StartsWith("```", StringComparison.Ordinal))
                return text;
            var firstNewline = text.IndexOf('\n');
            if (firstNewline < 0)
                return text;
            var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence <= firstNewline)
                return text.Substring(firstNewline + 1).Trim();
            return text.Substring(firstNewline + 1, lastFence - firstNewline - 1).Trim();
        }
    }

    // Pure geometry helpers: box_2d (0..1000, top-left origin) -> viewport UV -> camera ray & yaw billboard.
    public static class LabelGeometry
    {
        // Converts Gemini box_2d [ymin, xmin, ymax, xmax] (0..1000, top-left origin)
        // to Unity viewport UV (0..1, bottom-left origin).
        public static Vector2 BoxToViewportCenter(LabelDetection box)
        {
            var u = Mathf.Clamp01(((box.XMin + box.XMax) * 0.5f) / 1000f);
            var vFromTop = Mathf.Clamp01(((box.YMin + box.YMax) * 0.5f) / 1000f);
            return new Vector2(u, 1f - vFromTop);
        }

        // Converts viewport UV (0..1, bottom-left origin) into a world-space ray using the AR camera's
        // pose and the widened passthrough frustum at unit distance.
        public static Ray ViewportToWorldRay(Vector2 viewportUv, Vector3 cameraPosition, Quaternion cameraRotation,
            Vector2 frustumCenter, Vector2 frustumSize)
        {
            var localX = frustumCenter.x + (viewportUv.x - 0.5f) * frustumSize.x;
            var localY = frustumCenter.y + (viewportUv.y - 0.5f) * frustumSize.y;
            var localDir = new Vector3(localX, localY, 1f).normalized;
            var worldDir = cameraRotation * localDir;
            return new Ray(cameraPosition, worldDir);
        }

        // Estimates a fallback world distance clamped within [minDepth, maxDepth] when ARKit raycast misses.
        public static float EstimateFallbackDistance(LabelDetection box, float minDepth = 0.5f, float maxDepth = 4.0f,
            float defaultDepth = 1.8f)
        {
            var boxHeightNorm = Mathf.Clamp01((box.YMax - box.YMin) / 1000f);
            if (boxHeightNorm <= 0.01f)
                return Mathf.Clamp(defaultDepth, minDepth, maxDepth);
            // Larger apparent box height suggests a closer object; keep safely bounded.
            var estimated = 0.65f / Mathf.Sqrt(boxHeightNorm);
            return Mathf.Clamp(estimated, minDepth, maxDepth);
        }

        // Computes 2D Intersection-over-Union (IoU) between two normalized 0..1000 boxes.
        public static float ComputeBoxIoU(LabelDetection a, LabelDetection b)
        {
            var xLeft = Mathf.Max(a.XMin, b.XMin);
            var yTop = Mathf.Max(a.YMin, b.YMin);
            var xRight = Mathf.Min(a.XMax, b.XMax);
            var yBottom = Mathf.Min(a.YMax, b.YMax);

            if (xRight <= xLeft || yBottom <= yTop)
                return 0f;

            var interArea = (float)(xRight - xLeft) * (yBottom - yTop);
            var areaA = (float)(a.XMax - a.XMin) * (a.YMax - a.YMin);
            var areaB = (float)(b.XMax - b.XMin) * (b.YMax - b.YMin);
            var unionArea = areaA + areaB - interArea;
            return unionArea > 0f ? interArea / unionArea : 0f;
        }

        // Yaw-only billboard rotation so labels stay upright and never roll/tilt with head pitch.
        public static Quaternion YawBillboardRotation(Vector3 labelPosition, Vector3 headPosition)
        {
            var toLabel = labelPosition - headPosition;
            toLabel.y = 0f;
            if (toLabel.sqrMagnitude < 1e-6f)
                return Quaternion.identity;
            return Quaternion.LookRotation(toLabel.normalized, Vector3.up);
        }
    }

    // Pure-logic state tracker: deduplication, position smoothing, 8s TTL expiration, and fade alpha.
    public sealed class LabelTracker
    {
        readonly List<TrackedLabel> m_Active = new();
        readonly int m_MaxLabels;
        readonly float m_TtlSeconds;
        readonly float m_FadeSeconds;
        readonly float m_IoUDedupeThreshold;
        readonly float m_WorldProximityMeters;
        readonly float m_SmoothTime;
        int m_NextId = 1;

        public IReadOnlyList<TrackedLabel> ActiveLabels => m_Active;

        public LabelTracker(int maxLabels = 5, float ttlSeconds = 8.0f, float fadeSeconds = 1.0f,
            float iouDedupeThreshold = 0.35f, float worldProximityMeters = 0.45f, float smoothTime = 0.18f)
        {
            m_MaxLabels = Mathf.Max(1, maxLabels);
            m_TtlSeconds = Mathf.Max(0.5f, ttlSeconds);
            m_FadeSeconds = Mathf.Clamp(fadeSeconds, 0.1f, m_TtlSeconds);
            m_IoUDedupeThreshold = Mathf.Clamp01(iouDedupeThreshold);
            m_WorldProximityMeters = Mathf.Max(0.05f, worldProximityMeters);
            m_SmoothTime = Mathf.Max(0.01f, smoothTime);
        }

        public TrackedLabel Upsert(LabelDetection detection, Vector3 worldPosition, bool usedRaycastHit, float now)
        {
            TrackedLabel match = null;
            var bestScore = float.NegativeInfinity;

            for (var i = 0; i < m_Active.Count; i++)
            {
                var existing = m_Active[i];
                var iou = LabelGeometry.ComputeBoxIoU(existing.LastBox, detection);
                var dist = Vector3.Distance(existing.TargetPosition, worldPosition);
                var sameName = string.Equals(existing.NameId, detection.NameId, StringComparison.OrdinalIgnoreCase);

                var isDuplicate = iou >= m_IoUDedupeThreshold ||
                                  dist <= m_WorldProximityMeters ||
                                  (sameName && dist <= m_WorldProximityMeters * 2.2f);
                if (!isDuplicate)
                    continue;

                var score = iou * 2f + (sameName ? 1f : 0f) - dist;
                if (score > bestScore)
                {
                    bestScore = score;
                    match = existing;
                }
            }

            if (match != null)
            {
                if (detection.Confidence >= match.Confidence - 0.1f)
                    match.NameId = detection.NameId;
                match.Confidence = Mathf.Max(match.Confidence, detection.Confidence);
                match.LastBox = detection;
                match.TargetPosition = worldPosition;
                match.UsedRaycastHit = usedRaycastHit;
                match.LastUpdatedTime = now;
                return match;
            }

            var created = new TrackedLabel
            {
                Id = m_NextId++,
                NameId = detection.NameId,
                Confidence = detection.Confidence,
                LastBox = detection,
                TargetPosition = worldPosition,
                SmoothedPosition = worldPosition,
                UsedRaycastHit = usedRaycastHit,
                CreatedTime = now,
                LastUpdatedTime = now,
            };
            m_Active.Add(created);
            EnforceMaxLabels();
            return created;
        }

        // Advances smoothing and removes labels that have exceeded TTL (8 seconds).
        public int Tick(float now, float deltaTime)
        {
            var removed = 0;
            var alpha = deltaTime > 0f ? 1f - Mathf.Exp(-deltaTime / m_SmoothTime) : 0f;

            for (var i = m_Active.Count - 1; i >= 0; i--)
            {
                var item = m_Active[i];
                if (now - item.LastUpdatedTime >= m_TtlSeconds)
                {
                    m_Active.RemoveAt(i);
                    removed++;
                    continue;
                }

                if (alpha > 0f)
                    item.SmoothedPosition = Vector3.Lerp(item.SmoothedPosition, item.TargetPosition, alpha);
            }

            return removed;
        }

        public float ComputeAlpha(TrackedLabel label, float now)
        {
            var ageSinceUpdate = now - label.LastUpdatedTime;
            var remaining = m_TtlSeconds - ageSinceUpdate;
            if (remaining <= 0f)
                return 0f;

            var fadeOut = remaining < m_FadeSeconds ? Mathf.Clamp01(remaining / m_FadeSeconds) : 1f;
            var fadeIn = Mathf.Clamp01((now - label.CreatedTime) / 0.25f);
            return Mathf.Min(fadeIn, fadeOut);
        }

        public void Clear() => m_Active.Clear();

        void EnforceMaxLabels()
        {
            while (m_Active.Count > m_MaxLabels)
            {
                var evictIndex = 0;
                for (var i = 1; i < m_Active.Count; i++)
                {
                    if (m_Active[i].LastUpdatedTime < m_Active[evictIndex].LastUpdatedTime)
                        evictIndex = i;
                }
                m_Active.RemoveAt(evictIndex);
            }
        }
    }

    // Pure-logic thermal degradation policy for iPhone 11 (A13, 60Hz LCD).
    public static class ThermalPolicy
    {
        public static ThermalDecision Evaluate(string thermalState, float nominalInterval = 1.0f,
            float fairInterval = 1.5f, float seriousInterval = 2.5f)
        {
            var state = (thermalState ?? string.Empty).Trim().ToLowerInvariant();
            return state switch
            {
                "critical" => new ThermalDecision(
                    "critical",
                    0.65f,
                    seriousInterval,
                    true,
                    "HP terlalu panas (critical). Mode pindai dihentikan sementara agar perangkat dingin."),
                "serious" => new ThermalDecision(
                    "serious",
                    0.75f,
                    seriousInterval,
                    false,
                    "HP mulai panas (serious). Resolusi & kecepatan pindai diturunkan otomatis."),
                "fair" => new ThermalDecision(
                    "fair",
                    0.90f,
                    fairInterval,
                    false,
                    ""),
                _ => new ThermalDecision(
                    string.IsNullOrEmpty(state) ? "nominal" : state,
                    1.0f,
                    nominalInterval,
                    false,
                    ""),
            };
        }
    }

    // Offline Stage 2 mock Indonesian labels so the demo works and can be verified without network/API key.
    public static class MockLabelProvider
    {
        public static List<LabelDetection> GetSampleDetections() => new()
        {
            new LabelDetection("Meja", 520, 260, 820, 740, 0.94f),
            new LabelDetection("Laptop", 380, 390, 560, 610, 0.91f),
            new LabelDetection("Gelas", 460, 650, 590, 730, 0.88f),
            new LabelDetection("Kursi", 500, 80, 880, 250, 0.84f),
            new LabelDetection("Pintu", 180, 770, 820, 950, 0.82f),
        };
    }
}
