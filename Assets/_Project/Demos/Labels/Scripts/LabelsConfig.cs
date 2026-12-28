using System;
using System.IO;
using UnityEngine;

namespace CardboardXR.Demos.Labels
{
    // Centralized configuration for vbams Gemini integration and iPhone 11 performance budgets.
    // Model names and endpoints live ONLY here so they can be updated in one place.
    // Real API keys must NEVER be committed to source; load them from the gitignored local file
    // or use a short-lived ephemeral token from TokenServerUrl.
    [Serializable]
    public sealed class LabelsConfig
    {
        public const string k_LocalConfigFileName = "vbams_gemini_local.json";

        // Current official Gemini models (verified against Gemini API docs):
        // - Vision structured object detection (box_2d 0-1000 + strict JSON Schema): gemini-4-hydrogen
        //   (alternative low-cost/fast: gemini-3.8-flash or gemini-3.5-flash-lite)
        // - Live bidirectional voice Q&A (WebSocket BidiGenerateContent): gemini-3.8-live
        public string VisionModel = "gemini-4-hydrogen";
        public string LiveModel = "gemini-3.8-live";

        public string ApiBaseUrl = "https://generativelanguage.googleapis.com/v1beta";
        public string LiveWebSocketUrl =
            "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

        // Production / serious use: URL of your small backend that mints short-lived Live API
        // ephemeral tokens (e.g. https://your-server.example.com/api/ephemeral-token).
        public string TokenServerUrl = "";

        // Personal testing ONLY: loaded from gitignored local JSON file, never hardcoded here.
        public string LocalApiKey = "";

        // Snapshot budget (PRD FR-07, iPhone 11 A13 budget)
        public int MaxSnapshotEdgePx = 768;
        public int JpegQuality = 60;
        public float NominalScanIntervalSeconds = 1.0f;
        public float FairScanIntervalSeconds = 1.5f;
        public float SeriousScanIntervalSeconds = 2.5f;

        // Label filtering & lifecycle (PRD FR-09, FR-11, FR-12)
        public int MaxLabels = 5;
        public float MinConfidence = 0.55f;
        public float LabelTtlSeconds = 8.0f;
        public float LabelFadeSeconds = 1.0f;
        public float PositionSmoothTime = 0.18f;
        public float MinFallbackDepthMeters = 0.5f;
        public float MaxFallbackDepthMeters = 4.0f;
        public float DefaultFallbackDepthMeters = 1.8f;

        // Voice settings
        public int MicSampleRate = 16000;
        public int OutputSampleRate = 24000;
        public int MaxPushToTalkSeconds = 20;

        public string VisionPromptIndonesian =
            "Identifikasi maksimal 5 benda paling menonjol di ruangan pada gambar ini. " +
            "Gunakan nama benda singkat dalam Bahasa Indonesia (contoh: Meja, Gelas, Laptop, Kursi, Pintu). " +
            "PENTING: Jika ada manusia, selalu beri nama \"Orang\" saja — JANGAN pernah menebak nama pribadi atau mengenali wajah. " +
            "Kembalikan JSON sesuai skema dengan box_2d [ymin, xmin, ymax, xmax] ternormalisasi 0 sampai 1000 dan confidence 0.0 sampai 1.0.";

        public string VoiceSystemInstructionIndonesian =
            "Kamu adalah asisten VR vbams berbahasa Indonesia yang ramah, ringkas, dan jelas. " +
            "Pengguna sedang memakai headset VR passthrough di ruangan nyata dan bertanya tentang benda yang dilihatnya. " +
            "Jawab singkat (1-3 kalimat) dalam Bahasa Indonesia agar nyaman didengar di dalam headset. " +
            "Jangan pernah menebak nama orang atau melakukan pengenalan wajah; sebut manusia sebagai \"orang\" saja.";

        public bool HasLiveCredentials =>
            !string.IsNullOrWhiteSpace(TokenServerUrl) || !string.IsNullOrWhiteSpace(LocalApiKey);

        public bool HasVisionCredentials => !string.IsNullOrWhiteSpace(LocalApiKey);

        // Loads overrides from Application.persistentDataPath or StreamingAssets (both gitignored for secrets).
        public static LabelsConfig Load()
        {
            var config = new LabelsConfig();
            TryApplyJsonFile(Path.Combine(Application.persistentDataPath, k_LocalConfigFileName), config);
            TryApplyJsonFile(Path.Combine(Application.streamingAssetsPath, k_LocalConfigFileName), config);
            return config;
        }

        static void TryApplyJsonFile(string path, LabelsConfig target)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return;
                var json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                    return;
                JsonUtility.FromJsonOverwrite(json, target);
                Debug.Log($"[Labels] Loaded local config overrides from {Path.GetFileName(path)}");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Labels] Failed reading local config {path}: {ex.Message}");
            }
        }
    }
}
