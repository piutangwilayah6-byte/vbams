using System;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace CardboardXR.Demos.Labels
{
    // Push-to-talk Gemini Live API WebSocket voice client (gemini-3.8-live).
    // - Microphone is ONLY active while the user holds the Talk button (never always-on).
    // - Supports short-lived ephemeral tokens from TokenServerUrl (recommended) or LocalApiKey (dev).
    // - Streams 16 kHz PCM16 audio up, receives input/output Indonesian transcripts and 24 kHz PCM16 audio.
    // - Supports instant barge-in / interrupt when the user presses Talk while Gemini is speaking.
    public sealed class GeminiLiveVoiceClient : MonoBehaviour
    {
        const int k_AudioRingCapacity = 24000 * 16; // ~16 seconds of 24 kHz mono float audio

        LabelsConfig m_Config;
        ClientWebSocket m_Socket;
        CancellationTokenSource m_Cts;
        Task m_ReceiveLoop;
        bool m_Connected;
        bool m_SetupComplete;
        bool m_Recording;
        bool m_GeminiSpeaking;

        // Microphone capture (main thread)
        AudioClip m_MicClip;
        string m_MicDevice;
        int m_LastMicSample;
        float[] m_MicBuffer;
        byte[] m_PcmBytes;

        // Streaming audio playback ring buffer (written by WS receive task, read by Unity audio thread)
        AudioSource m_PlaybackSource;
        readonly float[] m_AudioRing = new float[k_AudioRingCapacity];
        int m_RingWrite;
        int m_RingRead;
        int m_RingCount;
        readonly object m_RingLock = new();

        // Thread-safe event queue to marshal transcripts/status back to Unity main thread
        readonly ConcurrentQueue<Action> m_MainThreadActions = new();

        public bool IsRecording => m_Recording;
        public bool IsSpeaking => m_GeminiSpeaking;

        public event Action<string> UserTranscriptUpdated;
        public event Action<string> AssistantTranscriptUpdated;
        public event Action<string> StatusChanged;

        string m_CurrentUserTranscript = "";
        string m_CurrentAssistantTranscript = "";

        [Serializable]
        sealed class EphemeralTokenResponse
        {
            public string token;
            public string name;
        }

        public void Initialize(LabelsConfig config)
        {
            m_Config = config;
            m_PlaybackSource = gameObject.AddComponent<AudioSource>();
            m_PlaybackSource.playOnAwake = false;
            m_PlaybackSource.loop = true;
            m_PlaybackSource.spatialBlend = 0f;

            // Streaming procedural AudioClip fed from the 24 kHz PCM ring buffer.
            var clip = AudioClip.Create("GeminiLiveOutput", m_Config.OutputSampleRate, 1,
                m_Config.OutputSampleRate, true, OnAudioRead);
            m_PlaybackSource.clip = clip;
            m_PlaybackSource.Play();

            m_MicBuffer = new float[m_Config.MicSampleRate];
            m_PcmBytes = new byte[m_Config.MicSampleRate * 2];
        }

        void Update()
        {
            while (m_MainThreadActions.TryDequeue(out var action))
                action?.Invoke();

            if (VbamsAudioBridge.IsAudioInterrupted && m_Recording)
            {
                Debug.Log("[Labels] Audio interrupted by iOS; stopping microphone.");
                EndPushToTalk();
                StatusChanged?.Invoke("Audio terganggu oleh sistem iOS. Coba tekan bicara lagi.");
                return;
            }

            if (m_Recording && m_MicClip != null)
                PumpMicrophoneSamples();

            bool hasAudio;
            lock (m_RingLock)
                hasAudio = m_RingCount > 0;
            m_GeminiSpeaking = hasAudio;
        }

        public async void BeginPushToTalk(byte[] optionalContextJpeg)
        {
            if (m_Config == null)
                return;

            // Interrupt any ongoing Gemini speech immediately (FR-15).
            InterruptPlayback();

            if (Application.internetReachability == NetworkReachability.NotReachable)
            {
                StatusChanged?.Invoke("Tidak ada internet untuk tanya suara.");
                return;
            }
            if (!m_Config.HasLiveCredentials)
            {
                StatusChanged?.Invoke("API key / token server Gemini belum diatur.");
                return;
            }
            if (Microphone.devices == null || Microphone.devices.Length == 0)
            {
                StatusChanged?.Invoke("Mikrofon tidak ditemukan atau izin mikrofon ditolak.");
                return;
            }

            VbamsAudioBridge.ConfigureAudioSession();

            m_CurrentUserTranscript = "";
            m_CurrentAssistantTranscript = "";
            UserTranscriptUpdated?.Invoke("");
            AssistantTranscriptUpdated?.Invoke("");
            StatusChanged?.Invoke("Menghubungkan suara ke Gemini...");

            var connected = await EnsureConnectedAsync();
            if (!connected || this == null)
                return;

            // Optionally send the latest single camera frame so Gemini understands what the user sees.
            if (optionalContextJpeg != null && optionalContextJpeg.Length > 0)
            {
                var frameMsg = "{\"realtimeInput\":{\"mediaChunks\":[{\"mimeType\":\"image/jpeg\",\"data\":\""
                    + Convert.ToBase64String(optionalContextJpeg) + "\"}]}}";
                _ = SendTextAsync(frameMsg);
            }

            m_MicDevice = Microphone.devices[0];
            m_LastMicSample = 0;
            m_MicClip = Microphone.Start(m_MicDevice, true, m_Config.MaxPushToTalkSeconds, m_Config.MicSampleRate);
            m_Recording = true;
            StatusChanged?.Invoke("Mendengarkan... (lepas tombol saat selesai)");
            Debug.Log("[Labels] Push-to-talk started");
        }

        public void EndPushToTalk()
        {
            if (!m_Recording)
                return;

            PumpMicrophoneSamples();
            m_Recording = false;
            if (!string.IsNullOrEmpty(m_MicDevice) && Microphone.IsRecording(m_MicDevice))
                Microphone.End(m_MicDevice);
            m_MicClip = null;

            if (m_Connected && m_SetupComplete)
                _ = SendTextAsync("{\"realtimeInput\":{\"audioStreamEnd\":true}}");

            StatusChanged?.Invoke("Menunggu jawaban Gemini...");
            Debug.Log("[Labels] Push-to-talk ended");
        }

        public void InterruptPlayback()
        {
            lock (m_RingLock)
            {
                m_RingWrite = 0;
                m_RingRead = 0;
                m_RingCount = 0;
            }
            m_GeminiSpeaking = false;
        }

        public void Shutdown()
        {
            EndPushToTalk();
            InterruptPlayback();
            try
            {
                m_Cts?.Cancel();
                m_Socket?.Dispose();
            }
            catch { }
            m_Socket = null;
            m_Connected = false;
            m_SetupComplete = false;
            VbamsAudioBridge.DeactivateAudioSession();
        }

        void OnDestroy() => Shutdown();

        async Task<bool> EnsureConnectedAsync()
        {
            if (m_Connected && m_Socket != null && m_Socket.State == WebSocketState.Open && m_SetupComplete)
                return true;

            try
            {
                m_Cts?.Cancel();
                m_Cts = new CancellationTokenSource();
                m_Socket?.Dispose();
                m_Socket = new ClientWebSocket();
                m_SetupComplete = false;

                string wsUrl;
                if (!string.IsNullOrWhiteSpace(m_Config.TokenServerUrl))
                {
                    var token = await FetchEphemeralTokenAsync(m_Config.TokenServerUrl, m_Cts.Token);
                    if (string.IsNullOrEmpty(token))
                    {
                        StatusChanged?.Invoke("Gagal mengambil ephemeral token dari server.");
                        return false;
                    }
                    wsUrl = $"{m_Config.LiveWebSocketUrl}?access_token={Uri.EscapeDataString(token)}";
                }
                else
                {
                    wsUrl = $"{m_Config.LiveWebSocketUrl}?key={Uri.EscapeDataString(m_Config.LocalApiKey.Trim())}";
                }

                await m_Socket.ConnectAsync(new Uri(wsUrl), m_Cts.Token);
                m_Connected = true;

                // Send initial BidiGenerateContentSetup configuring Indonesian audio + transcriptions.
                var escapedInst = m_Config.VoiceSystemInstructionIndonesian
                    .Replace("\\", "\\\\").Replace("\"", "\\\"");
                var setupJson = "{"
                    + "\"setup\":{"
                    + "\"model\":\"models/" + m_Config.LiveModel + "\","
                    + "\"generationConfig\":{\"responseModalities\":[\"AUDIO\"]},"
                    + "\"inputAudioTranscription\":{},"
                    + "\"outputAudioTranscription\":{},"
                    + "\"systemInstruction\":{\"parts\":[{\"text\":\"" + escapedInst + "\"}]}"
                    + "}"
                    + "}";
                await SendTextAsync(setupJson);

                m_ReceiveLoop = Task.Run(() => ReceiveLoopAsync(m_Cts.Token));

                // Wait briefly for setupComplete (up to 4s)
                var deadline = Time.realtimeSinceStartup + 4f;
                while (!m_SetupComplete && m_Connected && Time.realtimeSinceStartup < deadline)
                    await Task.Yield();

                if (!m_SetupComplete)
                {
                    StatusChanged?.Invoke("Sesi Gemini Live tidak merespons setup.");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                m_Connected = false;
                Debug.LogWarning($"[Labels] Live WebSocket connect failed: {ex.Message}");
                StatusChanged?.Invoke("Gagal terhubung ke Gemini Live.");
                return false;
            }
        }

        static async Task<string> FetchEphemeralTokenAsync(string tokenServerUrl, CancellationToken ct)
        {
            using var req = UnityWebRequest.PostWwwForm(tokenServerUrl, "");
            req.timeout = 8;
            var op = req.SendWebRequest();
            while (!op.isDone)
            {
                if (ct.IsCancellationRequested)
                {
                    req.Abort();
                    return null;
                }
                await Task.Yield();
            }
            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"[Labels] Ephemeral token fetch failed: {req.error}");
                return null;
            }
            var parsed = JsonUtility.FromJson<EphemeralTokenResponse>(req.downloadHandler.text);
            return !string.IsNullOrEmpty(parsed?.token) ? parsed.token : parsed?.name;
        }

        void PumpMicrophoneSamples()
        {
            var currentPos = Microphone.GetPosition(m_MicDevice);
            if (currentPos < 0 || currentPos == m_LastMicSample)
                return;

            var clipSamples = m_MicClip.samples;
            var count = currentPos > m_LastMicSample
                ? currentPos - m_LastMicSample
                : (clipSamples - m_LastMicSample) + currentPos;

            if (count <= 0)
                return;

            // Send in ~100ms chunks (1600 samples at 16kHz) to keep latency low.
            if (count < 1600 && m_Recording)
                return;

            count = Mathf.Min(count, m_MicBuffer.Length);
            m_MicClip.GetData(m_MicBuffer, m_LastMicSample);
            m_LastMicSample = (m_LastMicSample + count) % clipSamples;

            var byteCount = count * 2;
            for (var i = 0; i < count; i++)
            {
                var sample = (short)Mathf.Clamp(m_MicBuffer[i] * 32767f, -32768f, 32767f);
                m_PcmBytes[i * 2] = (byte)(sample & 0xFF);
                m_PcmBytes[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            }

            var b64 = Convert.ToBase64String(m_PcmBytes, 0, byteCount);
            var msg = "{\"realtimeInput\":{\"audio\":{\"mimeType\":\"audio/pcm;rate=16000\",\"data\":\"" + b64 + "\"}}}";
            _ = SendTextAsync(msg);
        }

        async Task SendTextAsync(string json)
        {
            if (m_Socket == null || m_Socket.State != WebSocketState.Open)
                return;
            try
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                await m_Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, m_Cts.Token);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Labels] Live WS send error: {ex.Message}");
            }
        }

        async Task ReceiveLoopAsync(CancellationToken ct)
        {
            var buffer = new byte[65536];
            var messageBuilder = new StringBuilder();
            try
            {
                while (!ct.IsCancellationRequested && m_Socket != null && m_Socket.State == WebSocketState.Open)
                {
                    messageBuilder.Length = 0;
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await m_Socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            m_Connected = false;
                            return;
                        }
                        messageBuilder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    }
                    while (!result.EndOfMessage);

                    HandleServerMessage(messageBuilder.ToString());
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                m_Connected = false;
                m_MainThreadActions.Enqueue(() =>
                {
                    Debug.LogWarning($"[Labels] Live WS receive ended: {ex.Message}");
                    StatusChanged?.Invoke("Koneksi suara terputus.");
                });
            }
        }

        void HandleServerMessage(string json)
        {
            if (string.IsNullOrEmpty(json))
                return;

            if (json.Contains("\"setupComplete\"", StringComparison.Ordinal))
            {
                m_SetupComplete = true;
                return;
            }

            if (json.Contains("\"interrupted\":true", StringComparison.Ordinal))
                InterruptPlayback();

            if (TryExtractNestedString(json, "\"inputTranscription\"", "\"text\"", out var userChunk))
            {
                m_MainThreadActions.Enqueue(() =>
                {
                    m_CurrentUserTranscript += userChunk;
                    UserTranscriptUpdated?.Invoke(m_CurrentUserTranscript.Trim());
                });
            }

            if (TryExtractNestedString(json, "\"outputTranscription\"", "\"text\"", out var modelChunk))
            {
                m_MainThreadActions.Enqueue(() =>
                {
                    m_CurrentAssistantTranscript += modelChunk;
                    AssistantTranscriptUpdated?.Invoke(m_CurrentAssistantTranscript.Trim());
                    StatusChanged?.Invoke("Gemini menjawab...");
                });
            }

            // Extract inline PCM audio chunks (audio/pcm;rate=24000) from serverContent.modelTurn.parts
            if (json.Contains("\"audio/pcm", StringComparison.Ordinal) &&
                TryExtractNestedString(json, "\"inlineData\"", "\"data\"", out var audioBase64))
            {
                EnqueuePcm16Base64(audioBase64);
            }

            if (json.Contains("\"turnComplete\":true", StringComparison.Ordinal))
            {
                m_MainThreadActions.Enqueue(() => StatusChanged?.Invoke("Siap bertanya lagi."));
            }
        }

        void EnqueuePcm16Base64(string base64)
        {
            try
            {
                var bytes = Convert.FromBase64String(base64);
                var sampleCount = bytes.Length / 2;
                lock (m_RingLock)
                {
                    for (var i = 0; i < sampleCount; i++)
                    {
                        var pcm = (short)(bytes[i * 2] | (bytes[i * 2 + 1] << 8));
                        m_AudioRing[m_RingWrite] = pcm / 32768f;
                        m_RingWrite = (m_RingWrite + 1) % k_AudioRingCapacity;
                        if (m_RingCount < k_AudioRingCapacity)
                            m_RingCount++;
                        else
                            m_RingRead = (m_RingRead + 1) % k_AudioRingCapacity;
                    }
                }
            }
            catch { }
        }

        // Unity audio-thread callback: streams decoded Gemini PCM into the AudioSource.
        void OnAudioRead(float[] data)
        {
            lock (m_RingLock)
            {
                for (var i = 0; i < data.Length; i++)
                {
                    if (m_RingCount > 0)
                    {
                        data[i] = m_AudioRing[m_RingRead];
                        m_RingRead = (m_RingRead + 1) % k_AudioRingCapacity;
                        m_RingCount--;
                    }
                    else
                    {
                        data[i] = 0f;
                    }
                }
            }
        }

        static bool TryExtractNestedString(string json, string sectionKey, string valueKey, out string value)
        {
            value = null;
            var secIdx = json.IndexOf(sectionKey, StringComparison.Ordinal);
            if (secIdx < 0)
                return false;
            var valIdx = json.IndexOf(valueKey, secIdx + sectionKey.Length, StringComparison.Ordinal);
            if (valIdx < 0)
                return false;
            var colon = json.IndexOf(':', valIdx + valueKey.Length);
            if (colon < 0)
                return false;
            var startQuote = json.IndexOf('"', colon + 1);
            if (startQuote < 0)
                return false;

            var sb = new StringBuilder();
            var escaped = false;
            for (var i = startQuote + 1; i < json.Length; i++)
            {
                var c = json[i];
                if (escaped)
                {
                    sb.Append(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => c });
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }
                else
                {
                    sb.Append(c);
                }
            }
            return false;
        }
    }
}
