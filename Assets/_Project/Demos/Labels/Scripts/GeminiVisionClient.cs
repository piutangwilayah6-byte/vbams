using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CardboardXR.Stereo;
using UnityEngine;
using UnityEngine.Networking;

namespace CardboardXR.Demos.Labels
{
    public readonly struct VisionScanResult
    {
        public readonly bool Success;
        public readonly List<LabelDetection> Labels;
        public readonly string ErrorMessage;
        public readonly int LatencyMs;

        public VisionScanResult(bool success, List<LabelDetection> labels, string errorMessage, int latencyMs)
        {
            Success = success;
            Labels = labels;
            ErrorMessage = errorMessage;
            LatencyMs = latencyMs;
        }
    }

    // Structured vision client that captures snapshots ONLY from PassthroughController.CameraTexture
    // (the same ARKit camera feed used for tracking/passthrough; NEVER opens a second camera),
    // downscales to <=768px JPEG ~60 in memory (never saved to disk), and requests strict JSON
    // bounding-box labels from Gemini generateContent.
    public sealed class GeminiVisionClient : IDisposable
    {
        readonly LabelsConfig m_Config;
        RenderTexture m_ScratchRt;
        Texture2D m_ScratchTex;
        int m_ScratchWidth;
        int m_ScratchHeight;
        bool m_Busy;

        public bool IsBusy => m_Busy;

        public GeminiVisionClient(LabelsConfig config)
        {
            m_Config = config;
        }

        // Captures a resized JPEG snapshot from the existing ARKit passthrough RenderTexture.
        // Returns null if passthrough has no image yet. Never writes any image to disk.
        public byte[] CapturePassthroughJpeg(PassthroughController passthrough)
        {
            if (passthrough == null || !passthrough.HasImage || passthrough.CameraTexture == null)
                return null;

            var src = passthrough.CameraTexture;
            var maxEdge = Mathf.Clamp(m_Config.MaxSnapshotEdgePx, 256, 768);
            var scale = Mathf.Min(1f, (float)maxEdge / Mathf.Max(src.width, src.height));
            var targetW = Mathf.Max(16, Mathf.RoundToInt(src.width * scale));
            var targetH = Mathf.Max(16, Mathf.RoundToInt(src.height * scale));

            EnsureScratchBuffers(targetW, targetH);

            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(src, m_ScratchRt);
                RenderTexture.active = m_ScratchRt;
                m_ScratchTex.ReadPixels(new Rect(0, 0, targetW, targetH), 0, 0, false);
                m_ScratchTex.Apply(false, false);
                return m_ScratchTex.EncodeToJPG(Mathf.Clamp(m_Config.JpegQuality, 35, 85));
            }
            finally
            {
                RenderTexture.active = prev;
            }
        }

        public async Task<VisionScanResult> DetectLabelsAsync(byte[] jpegBytes, CancellationToken ct)
        {
            if (m_Busy)
                return new VisionScanResult(false, null, "Pemindaian sebelumnya masih berjalan.", 0);
            if (jpegBytes == null || jpegBytes.Length == 0)
                return new VisionScanResult(false, null, "Frame kamera AR belum tersedia.", 0);
            if (Application.internetReachability == NetworkReachability.NotReachable)
                return new VisionScanResult(false, null, "Tidak ada koneksi internet.", 0);
            if (!m_Config.HasVisionCredentials)
                return new VisionScanResult(false, null, "API key Gemini belum diatur di konfigurasi lokal.", 0);

            m_Busy = true;
            var startMs = Environment.TickCount;
            try
            {
                var url = $"{m_Config.ApiBaseUrl.TrimEnd('/')}/models/{m_Config.VisionModel}:generateContent";
                var base64 = Convert.ToBase64String(jpegBytes);
                var bodyJson = BuildStructuredVisionRequestJson(m_Config.VisionPromptIndonesian, base64);
                var bodyBytes = Encoding.UTF8.GetBytes(bodyJson);

                using var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST);
                req.uploadHandler = new UploadHandlerRaw(bodyBytes);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = 12;
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("x-goog-api-key", m_Config.LocalApiKey.Trim());

                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    if (ct.IsCancellationRequested)
                    {
                        req.Abort();
                        return new VisionScanResult(false, null, "Pemindaian dibatalkan.", Environment.TickCount - startMs);
                    }
                    await Task.Yield();
                }

                var elapsedMs = Environment.TickCount - startMs;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    var code = req.responseCode;
                    var msg = code switch
                    {
                        401 or 403 => "API key Gemini ditolak (401/403). Periksa key lokal Anda.",
                        429 => "Kuota Gemini API habis / terlalu banyak permintaan (429).",
                        _ => $"Gagal menghubungi Gemini ({code}): {req.error}",
                    };
                    Debug.LogWarning($"[Labels] Vision HTTP error ({code}): {req.error}");
                    return new VisionScanResult(false, null, msg, elapsedMs);
                }

                var rawResponse = req.downloadHandler.text;
                if (!LabelJsonParser.TryExtractGenerateContentText(rawResponse, out var innerJson))
                {
                    Debug.LogWarning("[Labels] Vision response missing structured text payload.");
                    return new VisionScanResult(false, null, "Respons Gemini tidak sesuai format JSON.", elapsedMs);
                }

                var labels = LabelJsonParser.ParseAndValidate(innerJson, m_Config.MinConfidence, m_Config.MaxLabels);
                return new VisionScanResult(true, labels, "", elapsedMs);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Labels] Vision exception: {ex.Message}");
                return new VisionScanResult(false, null, "Terjadi kesalahan saat memindai benda.", Environment.TickCount - startMs);
            }
            finally
            {
                m_Busy = false;
            }
        }

        // Builds the generateContent JSON body with strict responseSchema matching PRD contract.
        static string BuildStructuredVisionRequestJson(string prompt, string base64Jpeg)
        {
            var escapedPrompt = EscapeJson(prompt);
            return "{"
                + "\"contents\":[{\"role\":\"user\",\"parts\":["
                + "{\"text\":\"" + escapedPrompt + "\"},"
                + "{\"inlineData\":{\"mimeType\":\"image/jpeg\",\"data\":\"" + base64Jpeg + "\"}}"
                + "]}],"
                + "\"generationConfig\":{"
                + "\"temperature\":0.2,"
                + "\"responseMimeType\":\"application/json\","
                + "\"responseSchema\":{"
                + "\"type\":\"OBJECT\","
                + "\"properties\":{"
                + "\"labels\":{"
                + "\"type\":\"ARRAY\","
                + "\"items\":{"
                + "\"type\":\"OBJECT\","
                + "\"properties\":{"
                + "\"name_id\":{\"type\":\"STRING\"},"
                + "\"box_2d\":{\"type\":\"ARRAY\",\"items\":{\"type\":\"INTEGER\"}},"
                + "\"confidence\":{\"type\":\"NUMBER\"}"
                + "},"
                + "\"required\":[\"name_id\",\"box_2d\",\"confidence\"]"
                + "}"
                + "}"
                + "},"
                + "\"required\":[\"labels\"]"
                + "}"
                + "}"
                + "}";
        }

        static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s))
                return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");
        }

        void EnsureScratchBuffers(int width, int height)
        {
            if (m_ScratchRt != null && m_ScratchWidth == width && m_ScratchHeight == height)
                return;
            ReleaseBuffers();
            m_ScratchWidth = width;
            m_ScratchHeight = height;
            m_ScratchRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) { name = "LabelsSnapshotRT" };
            m_ScratchTex = new Texture2D(width, height, TextureFormat.RGB24, false) { name = "LabelsSnapshotTex" };
        }

        void ReleaseBuffers()
        {
            if (m_ScratchRt != null)
            {
                m_ScratchRt.Release();
                UnityEngine.Object.Destroy(m_ScratchRt);
                m_ScratchRt = null;
            }
            if (m_ScratchTex != null)
            {
                UnityEngine.Object.Destroy(m_ScratchTex);
                m_ScratchTex = null;
            }
        }

        public void Dispose() => ReleaseBuffers();
    }
}
