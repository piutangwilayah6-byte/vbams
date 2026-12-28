using System;
using System.Collections.Generic;
using System.Threading;
using CardboardXR.Stereo;
using CardboardXR.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CardboardXR.Demos.Labels
{
    // vbams — Real-time Indonesian object labeling & voice Q&A demo for iPhone 11 Cardboard VR.
    // - Stage 2 (offline): Mode Contoh renders up to 5 Indonesian mock labels anchored to ARKit planes.
    // - Stage 3 (online): Mode Gemini captures <=1 fps snapshots from the SAME ARKit passthrough
    //   texture (never opens a second camera), sends structured JSON vision requests, and anchors
    //   validated labels in 3D room space.
    // - Stage 4 (voice): Push-to-talk Indonesian Q&A over Gemini Live API with live transcripts and
    //   instant barge-in interrupt.
    // Logs all events with prefix [Labels].
    public sealed class LabelsDemo : Demo
    {
        const string k_ConsentPrefKey = "VbamsLabelsCameraConsentV1";
        const float k_ThermalCheckInterval = 2.0f;

        CoreServices m_Core;
        LabelsConfig m_Config;
        LabelTracker m_Tracker;
        GeminiVisionClient m_Vision;
        GeminiLiveVoiceClient m_Voice;
        CancellationTokenSource m_ScanCts;

        // Spawned 3D label cards under core.Boundary.transform so they stay fixed in room space.
        Transform m_LabelsRoot;
        Material m_MarkerMaterial;
        readonly Dictionary<int, LabelCardView> m_CardViews = new();
        readonly List<int> m_StaleViewIds = new();

        // Runtime UI panels
        RectTransform m_ControlPanel;
        RectTransform m_ConsentPanel;
        RectTransform m_SeeingBadge;
        RectTransform m_TranscriptPanel;

        TMP_Text m_StatusText;
        TMP_Text m_ThermalText;
        TMP_Text m_UserTranscriptText;
        TMP_Text m_AssistantTranscriptText;
        M3Button m_ScanButton;
        M3Button m_MockButton;
        M3Button m_TalkButton;
        HoldButtonHandler m_TalkHold;

        bool m_HasConsent;
        bool m_ScanningLive;
        bool m_ScanningMock;
        float m_NextScanTime;
        float m_CurrentScanInterval = 1.0f;
        float m_NextThermalCheck;
        float m_OriginalRenderScale = 1.0f;
        string m_LastThermalState = "nominal";
        bool m_WarnedHandsHeat;

        public override void OnDemoEnter(CoreServices core)
        {
            m_Core = core;
            m_Config = LabelsConfig.Load();
            m_Tracker = new LabelTracker(
                m_Config.MaxLabels,
                m_Config.LabelTtlSeconds,
                m_Config.LabelFadeSeconds,
                smoothTime: m_Config.PositionSmoothTime);
            m_Vision = new GeminiVisionClient(m_Config);
            m_Voice = gameObject.AddComponent<GeminiLiveVoiceClient>();
            m_Voice.Initialize(m_Config);
            m_Voice.UserTranscriptUpdated += OnUserTranscriptUpdated;
            m_Voice.AssistantTranscriptUpdated += OnAssistantTranscriptUpdated;
            m_Voice.StatusChanged += OnVoiceStatusChanged;

            m_CurrentScanInterval = m_Config.NominalScanIntervalSeconds;
            m_HasConsent = PlayerPrefs.GetInt(k_ConsentPrefKey, 0) == 1;

            // Target 60 fps on iPhone 11 60Hz LCD to save heat.
            if (DeviceState.Supported && DeviceState.ScreenMaximumFramesPerSecond <= 60)
                Application.targetFrameRate = 60;

            if (m_Core.Rig != null)
                m_OriginalRenderScale = m_Core.Rig.RenderScale;

            // Parent 3D labels under Boundary so they stay anchored in room space as the head moves.
            var rootObj = new GameObject("Vbams Labels Root");
            rootObj.transform.SetParent(m_Core.Boundary.transform, false);
            m_LabelsRoot = rootObj.transform;

            var unlitShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            if (unlitShader != null)
            {
                m_MarkerMaterial = new Material(unlitShader)
                {
                    name = "LabelMarker",
                    color = new Color(0.32f, 0.82f, 1f, 1f),
                };
            }

            if (m_Core.Settings != null)
                m_Core.Settings.OpenChanged += OnSettingsOpenChanged;

            BuildUi();
            UpdateUiState();
            Debug.Log($"[Labels] Ready (vision={m_Config.VisionModel}, live={m_Config.LiveModel}, consent={m_HasConsent})");
        }

        public override void OnDemoExit(CoreServices core)
        {
            StopAllScanning("keluar demo");

            if (m_TalkHold != null)
            {
                m_TalkHold.HoldStarted -= OnTalkHoldStarted;
                m_TalkHold.HoldEnded -= OnTalkHoldEnded;
            }
            if (core != null && core.Gaze != null)
                core.Gaze.SuppressHold = false;
            if (core != null && core.Settings != null)
                core.Settings.OpenChanged -= OnSettingsOpenChanged;
            if (core != null && core.Rig != null)
                core.Rig.SetRenderScale(m_OriginalRenderScale);

            if (m_Voice != null)
            {
                m_Voice.UserTranscriptUpdated -= OnUserTranscriptUpdated;
                m_Voice.AssistantTranscriptUpdated -= OnAssistantTranscriptUpdated;
                m_Voice.StatusChanged -= OnVoiceStatusChanged;
                m_Voice.Shutdown();
            }

            m_Vision?.Dispose();
            m_Vision = null;

            m_Tracker?.Clear();
            m_CardViews.Clear();

            if (m_LabelsRoot != null)
            {
                Destroy(m_LabelsRoot.gameObject);
                m_LabelsRoot = null;
            }
            if (m_MarkerMaterial != null)
            {
                Destroy(m_MarkerMaterial);
                m_MarkerMaterial = null;
            }

            Debug.Log("[Labels] Exited and cleaned up");
        }

        void Update()
        {
            if (m_Core == null)
                return;

            var now = Time.unscaledTime;

            // Keep "Gemini sedang melihat" badge softly visible near top of user's view while live scanning.
            if (m_SeeingBadge != null && m_SeeingBadge.gameObject.activeSelf)
                WorldUi.PlaceInFront(m_SeeingBadge, m_Core.Head, 1.45f, 18f, 0f);

            // Monitor iOS thermal state and warn if user manually turned on hand tracking.
            if (now >= m_NextThermalCheck)
            {
                m_NextThermalCheck = now + k_ThermalCheckInterval;
                CheckThermalAndHands();
            }

            // Periodic scan tick (<=1 fps nominal, slower when warm).
            if ((m_ScanningLive || m_ScanningMock) && now >= m_NextScanTime)
            {
                m_NextScanTime = now + m_CurrentScanInterval;
                if (m_ScanningMock)
                    RunMockScan(now);
                else if (m_ScanningLive && !m_Vision.IsBusy)
                    RunGeminiScanAsync();
            }

            // Advance label smoothing & 8s TTL expiration, then sync 3D card views.
            m_Tracker.Tick(now, Time.unscaledDeltaTime);
            SyncCardViews(now);
        }

        void CheckThermalAndHands()
        {
            if (m_Core.HandTracker != null && m_Core.HandTracker.enabled && !m_WarnedHandsHeat)
            {
                m_WarnedHandsHeat = true;
                Debug.LogWarning("[Labels] Hand tracking enabled by user on Labels demo; watch iPhone 11 heat");
                SetThermalBanner("Hand tracking aktif: HP bisa lebih cepat panas di iPhone 11.");
            }

            if (!DeviceState.Supported)
                return;

            var state = DeviceState.ThermalState;
            if (state == m_LastThermalState)
                return;

            m_LastThermalState = state;
            var decision = ThermalPolicy.Evaluate(
                state,
                m_Config.NominalScanIntervalSeconds,
                m_Config.FairScanIntervalSeconds,
                m_Config.SeriousScanIntervalSeconds);

            m_CurrentScanInterval = decision.ScanIntervalSeconds;
            if (m_Core.Rig != null)
                m_Core.Rig.SetRenderScale(m_OriginalRenderScale * decision.RenderScale);

            Debug.Log($"[Labels] Thermal state -> {decision.State}: renderScale={decision.RenderScale:F2}, interval={decision.ScanIntervalSeconds:F1}s");

            if (!string.IsNullOrEmpty(decision.UserMessage))
                SetThermalBanner(decision.UserMessage);
            else if (!m_WarnedHandsHeat)
                SetThermalBanner("");

            if (decision.StopScanning && (m_ScanningLive || m_ScanningMock))
            {
                StopAllScanning("HP terlalu panas (critical)");
                SetStatus(decision.UserMessage);
            }
        }

        void OnSettingsOpenChanged(bool open)
        {
            if (open && m_TalkHold != null && m_TalkHold.IsHolding)
                m_TalkHold.Release();
        }

        // --- Scan controls ---

        void OnScanButtonClicked()
        {
            if (m_ScanningLive)
            {
                StopAllScanning("tombol Berhenti");
                SetStatus("Pemindaian dihentikan. Tidak ada gambar yang dikirim.");
                return;
            }

            if (!m_HasConsent)
            {
                ShowConsentScreen(true);
                return;
            }

            StartLiveScanning();
        }

        void OnMockButtonClicked()
        {
            if (m_ScanningMock)
            {
                StopAllScanning("tombol Contoh dimatikan");
                SetStatus("Mode contoh dihentikan.");
                return;
            }

            StopAllScanning("beralih ke mode contoh");
            m_ScanningMock = true;
            m_NextScanTime = 0f;
            SetStatus("Mode Contoh aktif (offline, tanpa Gemini).");
            UpdateUiState();
            Debug.Log("[Labels] Mock scan started");
        }

        void OnConsentAccepted()
        {
            m_HasConsent = true;
            PlayerPrefs.SetInt(k_ConsentPrefKey, 1);
            PlayerPrefs.Save();
            ShowConsentScreen(false);
            Debug.Log("[Labels] Camera transmission consent granted");
            StartLiveScanning();
        }

        void OnConsentDeclined()
        {
            ShowConsentScreen(false);
            SetStatus("Pengiriman kamera dibatalkan. Anda tetap bisa memakai Mode Contoh (offline).");
            Debug.Log("[Labels] Camera transmission consent declined");
        }

        void StartLiveScanning()
        {
            if (Application.internetReachability == NetworkReachability.NotReachable)
            {
                SetStatus("Tidak ada internet. Gunakan Mode Contoh atau sambungkan Wi-Fi.");
                Debug.LogWarning("[Labels] Cannot start live scan: offline");
                return;
            }
            if (!m_Config.HasVisionCredentials)
            {
                SetStatus("API key Gemini belum diatur di vbams_gemini_local.json. Coba Mode Contoh dulu.");
                Debug.LogWarning("[Labels] Cannot start live scan: LocalApiKey missing");
                return;
            }

            StopAllScanning("memulai pindai Gemini");
            m_ScanCts = new CancellationTokenSource();
            m_ScanningLive = true;
            m_NextScanTime = 0f;
            SetStatus("Memindai ruangan dengan Gemini...");
            UpdateUiState();
            Debug.Log("[Labels] Live Gemini scan started");
        }

        void StopAllScanning(string reason)
        {
            var wasActive = m_ScanningLive || m_ScanningMock;
            m_ScanningLive = false;
            m_ScanningMock = false;
            m_ScanCts?.Cancel();
            m_ScanCts?.Dispose();
            m_ScanCts = null;
            UpdateUiState();
            if (wasActive)
                Debug.Log($"[Labels] Scanning stopped ({reason})");
        }

        void RunMockScan(float now)
        {
            var detections = MockLabelProvider.GetSampleDetections();
            PlaceDetections(detections, now, isMock: true);
        }

        async void RunGeminiScanAsync()
        {
            var jpeg = m_Vision.CapturePassthroughJpeg(m_Core.Passthrough);
            if (jpeg == null)
            {
                SetStatus("Menunggu frame kamera AR...");
                return;
            }

            // Capture camera pose at snapshot time so raycast matches the exact image sent to Gemini.
            var cam = m_Core.Passthrough.ArCamera;
            var camPos = cam != null ? cam.transform.position : m_Core.Head.position;
            var camRot = cam != null ? cam.transform.rotation : m_Core.Head.rotation;
            var frustumCenter = m_Core.Passthrough.FrustumCenter;
            var frustumSize = m_Core.Passthrough.FrustumSize;
            var token = m_ScanCts != null ? m_ScanCts.Token : CancellationToken.None;

            var result = await m_Vision.DetectLabelsAsync(jpeg, token);
            if (this == null || !m_ScanningLive)
                return;

            if (!result.Success)
            {
                SetStatus(result.ErrorMessage);
                return;
            }

            var now = Time.unscaledTime;
            PlaceDetections(result.Labels, now, isMock: false, camPos, camRot, frustumCenter, frustumSize);
            SetStatus($"Gemini aktif ({result.Labels.Count} label, {result.LatencyMs} ms)");
            Debug.Log($"[Labels] Vision returned {result.Labels.Count} valid labels in {result.LatencyMs} ms");
        }

        void PlaceDetections(List<LabelDetection> detections, float now, bool isMock,
            Vector3? overrideCamPos = null, Quaternion? overrideCamRot = null,
            Vector2? overrideFrustumCenter = null, Vector2? overrideFrustumSize = null)
        {
            if (detections == null || detections.Count == 0)
                return;

            var cam = m_Core.Passthrough != null ? m_Core.Passthrough.ArCamera : null;
            var camPos = overrideCamPos ?? (cam != null ? cam.transform.position : m_Core.Head.position);
            var camRot = overrideCamRot ?? (cam != null ? cam.transform.rotation : m_Core.Head.rotation);
            var frustumCenter = overrideFrustumCenter ??
                (m_Core.Passthrough != null && m_Core.Passthrough.HasImage ? m_Core.Passthrough.FrustumCenter : Vector2.zero);
            var frustumSize = overrideFrustumSize ??
                (m_Core.Passthrough != null && m_Core.Passthrough.HasImage ? m_Core.Passthrough.FrustumSize : new Vector2(1.25f, 0.78f));

            var surfaceMask = m_Core.Gaze != null ? m_Core.Gaze.RealSurfaceMask : (LayerMask)Physics.DefaultRaycastLayers;
            var fallbackCount = 0;

            for (var i = 0; i < detections.Count; i++)
            {
                var det = detections[i];
                var uv = LabelGeometry.BoxToViewportCenter(det);
                var ray = LabelGeometry.ViewportToWorldRay(uv, camPos, camRot, frustumCenter, frustumSize);

                Vector3 worldPos;
                bool hitSurface;
                if (surfaceMask.value != 0 && Physics.Raycast(ray, out var hit, m_Config.MaxFallbackDepthMeters, surfaceMask))
                {
                    worldPos = hit.point;
                    hitSurface = true;
                }
                else
                {
                    var fallbackDist = LabelGeometry.EstimateFallbackDistance(
                        det, m_Config.MinFallbackDepthMeters, m_Config.MaxFallbackDepthMeters, m_Config.DefaultFallbackDepthMeters);
                    worldPos = ray.GetPoint(fallbackDist);
                    hitSurface = false;
                    fallbackCount++;
                }

                m_Tracker.Upsert(det, worldPos, hitSurface, now);
            }

            if (fallbackCount > 0)
            {
                Debug.Log($"[Labels] {(isMock ? "Mock" : "Vision")}: {fallbackCount}/{detections.Count} label pakai jarak perkiraan (0.5-4m, tanpa LiDAR / plane belum kena)");
            }
        }

        void SyncCardViews(float now)
        {
            var active = m_Tracker.ActiveLabels;
            var headPos = m_Core.Head.position;
            var headForward = m_Core.Head.forward;

            // Remove views whose tracked labels expired.
            m_StaleViewIds.Clear();
            foreach (var kv in m_CardViews)
            {
                var stillActive = false;
                for (var i = 0; i < active.Count; i++)
                {
                    if (active[i].Id == kv.Key)
                    {
                        stillActive = true;
                        break;
                    }
                }
                if (!stillActive)
                    m_StaleViewIds.Add(kv.Key);
            }
            for (var i = 0; i < m_StaleViewIds.Count; i++)
            {
                var id = m_StaleViewIds[i];
                if (m_CardViews.TryGetValue(id, out var view) && view != null)
                    Destroy(view.gameObject);
                m_CardViews.Remove(id);
            }

            // Update or spawn active card views.
            for (var i = 0; i < active.Count; i++)
            {
                var item = active[i];
                if (!m_CardViews.TryGetValue(item.Id, out var view) || view == null)
                {
                    view = LabelCardView.Create(m_LabelsRoot, item.Id, m_MarkerMaterial);
                    m_CardViews[item.Id] = view;
                }

                var alpha = m_Tracker.ComputeAlpha(item, now);
                var toLabel = (item.SmoothedPosition - headPos).normalized;
                var isGazed = Vector3.Dot(headForward, toLabel) > 0.96f;
                view.UpdateView(item.NameId, item.SmoothedPosition, headPos, alpha, isGazed);
            }
        }

        // --- Push-to-talk voice controls ---

        void OnTalkHoldStarted()
        {
            if (m_Core != null && m_Core.Gaze != null)
                m_Core.Gaze.SuppressHold = true;

            // Attach a single camera frame only if user has already consented to camera transmission.
            byte[] contextFrame = m_HasConsent ? m_Vision.CapturePassthroughJpeg(m_Core.Passthrough) : null;
            m_Voice.BeginPushToTalk(contextFrame);
            UpdateUiState();
        }

        void OnTalkHoldEnded()
        {
            if (m_Core != null && m_Core.Gaze != null)
                m_Core.Gaze.SuppressHold = false;

            m_Voice.EndPushToTalk();
            UpdateUiState();
        }

        void OnUserTranscriptUpdated(string text)
        {
            if (m_UserTranscriptText != null)
                m_UserTranscriptText.text = string.IsNullOrEmpty(text) ? "" : $"Anda: {text}";
            UpdateTranscriptVisibility();
        }

        void OnAssistantTranscriptUpdated(string text)
        {
            if (m_AssistantTranscriptText != null)
                m_AssistantTranscriptText.text = string.IsNullOrEmpty(text) ? "" : $"Gemini: {text}";
            UpdateTranscriptVisibility();
        }

        void OnVoiceStatusChanged(string status) => SetStatus(status);

        // --- UI construction (WorldUi / M3) ---

        void BuildUi()
        {
            const float panelDist = 1.55f;

            // 1. Main control panel (left-of-center so center view of the room stays unobstructed)
            m_ControlPanel = WorldUi.Panel("Labels Control Panel", transform, new Vector2(480f, 290f), panelDist);
            M3.Text("Title", m_ControlPanel, "vbams — Label Benda", M3Theme.Type.TitleLarge,
                new Vector2(0f, 112f), new Vector2(440f, 36f));

            m_StatusText = M3.Text("Status", m_ControlPanel, "Siap memindai ruangan.", M3Theme.Type.BodyLarge,
                new Vector2(0f, 64f), new Vector2(440f, 52f));

            m_ThermalText = M3.Text("Thermal", m_ControlPanel, "", M3Theme.Type.BodyMedium,
                new Vector2(0f, 16f), new Vector2(440f, 34f), new Color(1f, 0.78f, 0.32f, 1f));

            m_ScanButton = M3.Button("Pindai", m_ControlPanel, "Pindai", M3Button.Variant.Filled,
                new Vector2(-110f, -42f), OnScanButtonClicked, "visibility", 200f);

            m_MockButton = M3.Button("Contoh", m_ControlPanel, "Mode Contoh", M3Button.Variant.Tonal,
                new Vector2(110f, -42f), OnMockButtonClicked, "label", 200f);

            m_TalkButton = M3.Button("Tahan Bicara", m_ControlPanel, "Tahan untuk Tanya Gemini",
                M3Button.Variant.Outlined, new Vector2(0f, -108f), null, "mic", 420f);
            m_TalkHold = m_TalkButton.gameObject.AddComponent<HoldButtonHandler>();
            m_TalkHold.HoldStarted += OnTalkHoldStarted;
            m_TalkHold.HoldEnded += OnTalkHoldEnded;

            WorldUi.PlaceInFront(m_ControlPanel, m_Core.Head, panelDist, -12f, -26f);

            // 2. Always-visible "Gemini sedang melihat" privacy indicator badge (hidden unless live scanning)
            m_SeeingBadge = WorldUi.Panel("Gemini Seeing Badge", transform, new Vector2(360f, 64f), 1.45f,
                new Color(0.68f, 0.14f, 0.14f, 0.94f), M3Theme.k_ShapeFull);
            M3.Icon("EyeIcon", m_SeeingBadge, "visibility", 24f, new Vector2(-132f, 0f), Color.white);
            var badgeText = M3.Text("BadgeText", m_SeeingBadge, "Gemini sedang melihat", M3Theme.Type.TitleMedium,
                new Vector2(18f, 0f), new Vector2(276f, 40f), Color.white);
            badgeText.fontStyle = FontStyles.Bold;
            m_SeeingBadge.gameObject.SetActive(false);

            // 3. Large readable transcript panel (right-of-center)
            m_TranscriptPanel = WorldUi.Panel("Transcript Panel", transform, new Vector2(520f, 260f), panelDist);
            M3.Text("TranscriptTitle", m_TranscriptPanel, "Tanya Jawab Gemini", M3Theme.Type.TitleMedium,
                new Vector2(0f, 100f), new Vector2(480f, 32f));
            m_UserTranscriptText = M3.Text("UserTranscript", m_TranscriptPanel, "", M3Theme.Type.BodyLarge,
                new Vector2(0f, 44f), new Vector2(476f, 64f), new Color(0.75f, 0.90f, 1f, 1f), TextAlignmentOptions.TopLeft);
            m_AssistantTranscriptText = M3.Text("AssistantTranscript", m_TranscriptPanel, "", M3Theme.Type.HeadlineSmall,
                new Vector2(0f, -48f), new Vector2(476f, 118f), Color.white, TextAlignmentOptions.TopLeft);
            WorldUi.PlaceInFront(m_TranscriptPanel, m_Core.Head, panelDist, -8f, 26f);
            m_TranscriptPanel.gameObject.SetActive(false);

            // 4. Privacy consent modal panel (Bahasa Indonesia, shown before first camera frame is sent)
            m_ConsentPanel = WorldUi.Panel("Consent Panel", transform, new Vector2(540f, 340f), 1.4f,
                new Color(0.08f, 0.10f, 0.14f, 0.98f), M3Theme.k_ShapeLarge);
            M3.Text("ConsentTitle", m_ConsentPanel, "Persetujuan Pengiriman Kamera", M3Theme.Type.TitleLarge,
                new Vector2(0f, 126f), new Vector2(490f, 40f));
            M3.Text("ConsentBody", m_ConsentPanel,
                "Saat mode Pindai aktif, foto ruangan dari kamera iPhone akan dikirim ke server Google Gemini (maks. 1 foto/detik) untuk mengenali nama benda.\n\n" +
                "• Gambar tidak disimpan di HP atau server oleh vbams.\n" +
                "• Tidak ada pengenalan wajah (orang hanya dilabeli \"Orang\").\n" +
                "• Mintalah izin orang di sekitar sebelum memindai.",
                M3Theme.Type.BodyLarge, new Vector2(0f, 10f), new Vector2(490f, 178f),
                M3Theme.OnSurface, TextAlignmentOptions.TopLeft);
            M3.Button("Setuju", m_ConsentPanel, "Setuju & Pindai", M3Button.Variant.Filled,
                new Vector2(-116f, -124f), OnConsentAccepted, "check", 220f);
            M3.Button("Batal", m_ConsentPanel, "Batal", M3Button.Variant.Outlined,
                new Vector2(126f, -124f), OnConsentDeclined, "close", 180f);
            m_ConsentPanel.gameObject.SetActive(false);
        }

        void ShowConsentScreen(bool show)
        {
            if (m_ConsentPanel == null)
                return;
            if (show)
                WorldUi.PlaceInFront(m_ConsentPanel, m_Core.Head, 1.4f, 0f, 0f);
            m_ConsentPanel.gameObject.SetActive(show);
        }

        void UpdateUiState()
        {
            if (m_ScanButton != null)
            {
                m_ScanButton.Text = m_ScanningLive ? "Berhenti" : "Pindai";
                m_ScanButton.Icon = m_ScanningLive ? "stop" : "visibility";
                m_ScanButton.Selected = m_ScanningLive;
            }
            if (m_MockButton != null)
            {
                m_MockButton.Text = m_ScanningMock ? "Stop Contoh" : "Mode Contoh";
                m_MockButton.Selected = m_ScanningMock;
            }
            if (m_TalkButton != null && m_Voice != null)
            {
                m_TalkButton.Selected = m_Voice.IsRecording;
                m_TalkButton.Text = m_Voice.IsRecording
                    ? "Sedang Merekam... (Lepas)"
                    : "Tahan untuk Tanya Gemini";
            }
            if (m_SeeingBadge != null)
                m_SeeingBadge.gameObject.SetActive(m_ScanningLive);
        }

        void UpdateTranscriptVisibility()
        {
            if (m_TranscriptPanel == null)
                return;
            var hasContent = !string.IsNullOrEmpty(m_UserTranscriptText?.text) ||
                             !string.IsNullOrEmpty(m_AssistantTranscriptText?.text);
            m_TranscriptPanel.gameObject.SetActive(hasContent);
        }

        void SetStatus(string message)
        {
            if (m_StatusText != null)
                m_StatusText.text = message;
        }

        void SetThermalBanner(string message)
        {
            if (m_ThermalText != null)
                m_ThermalText.text = message;
        }
    }
}
