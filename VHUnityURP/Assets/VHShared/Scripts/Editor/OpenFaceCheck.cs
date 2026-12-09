using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Ride.Sensing;
using UnityEditor;
using UnityEngine;

namespace VHLab.Editor
{
    /// <summary>
    /// Sends one frame to the local OpenFace service through RIDE's request contract and parser,
    /// the same path SensingSystemOpenFace uses at runtime.
    /// </summary>
    /// <remarks>
    /// Batch mode (exit code 0 on success):
    /// Unity -batchmode -quit -projectPath VHUnityURP -executeMethod VHLab.Editor.OpenFaceCheck.RunFromCommandLine
    ///       [-openFaceUrl http://127.0.0.1:5101/analyze] [-openFaceImage path/to/face.jpg]
    /// Without -openFaceImage a blank gray frame is sent, which checks the pipeline but finds no face.
    /// </remarks>
    public static class OpenFaceCheck
    {
        const string ImageArgument = "-openFaceImage";

        [MenuItem("VHLab/Services/Check OpenFace")]
        public static void RunFromMenu()
        {
            bool ok = Run(null, out string report);
            EditorUtility.DisplayDialog("OpenFace", report, "OK");
            if (!ok)
                Debug.LogWarning(report);
        }

        public static void RunFromCommandLine()
        {
            string[] arguments = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(arguments, ImageArgument);
            string imagePath = index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;

            bool ok = Run(imagePath, out string report);
            Debug.Log($"[VHLab] OpenFace check {(ok ? "passed" : "FAILED")}\n{report}");
            EditorApplication.Exit(ok ? 0 : 1);
        }

        static bool Run(string imagePath, out string report)
        {
            var log = new StringBuilder();
            try
            {
                if (!CheckEndpointWiring(log))
                {
                    report = log.ToString();
                    return false;
                }

                byte[] jpg = LoadFrame(imagePath, log);
                string uri = VHLabOpenFace.ResolveAnalyzeUri();
                log.AppendLine($"POST {uri} ({jpg.Length} bytes)");

                var payload = new
                {
                    image_base64 = Convert.ToBase64String(jpg),
                    include_landmarks = true,
                    include_gaze = true,
                    include_emotions = true,
                    include_action_units = true
                };

                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                var started = DateTime.UtcNow;
                var content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");
                HttpResponseMessage response = client.PostAsync(uri, content).GetAwaiter().GetResult();
                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                double milliseconds = (DateTime.UtcNow - started).TotalMilliseconds;

                if (!response.IsSuccessStatusCode)
                {
                    log.AppendLine($"HTTP {(int)response.StatusCode}: {body}");
                    log.AppendLine($"Start the service with: {VHLabOpenFace.StartCommand}");
                    report = log.ToString();
                    return false;
                }

                SensingFrameResponse frame = OpenFaceSensingResponseParser.Parse(body);
                log.AppendLine($"HTTP 200 in {milliseconds:0} ms, provider {frame.provider}");
                log.AppendLine($"Capabilities: {frame.capabilities}");
                log.AppendLine($"Faces: {frame.faces.Length}");

                SensingFaceResult face = frame.PrimaryFace;
                if (face != null && face.hasFace)
                {
                    log.AppendLine($"Confidence {face.confidence:0.00}, landmarks {face.landmarks.Length}, " +
                        $"action units {face.actionUnits.Length}, gaze pitch {face.gazePitch:0.0} yaw {face.gazeYaw:0.0}");
                    var emotions = SensingFrameConversions.ToEmotionResponse(frame, face);
                    log.AppendLine($"Emotions: {JsonConvert.SerializeObject(emotions)}");
                }

                bool needFace = !string.IsNullOrEmpty(imagePath);
                if (needFace && (face == null || !face.hasFace))
                {
                    log.AppendLine("No face detected in the supplied image.");
                    report = log.ToString();
                    return false;
                }

                report = log.ToString();
                return true;
            }
            catch (Exception exception)
            {
                log.AppendLine($"{exception.GetType().Name}: {exception.Message}");
                log.AppendLine($"Start the service with: {VHLabOpenFace.StartCommand}");
                report = log.ToString();
                return false;
            }
        }

        /// <summary>
        /// Confirms VHLabOpenFace can still reach RIDE's private endpoint field.
        /// </summary>
        static bool CheckEndpointWiring(StringBuilder log)
        {
            var host = new GameObject("VHLab OpenFace check") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var system = host.AddComponent<SensingSystemOpenFace>();
                if (!VHLabOpenFace.Configure(system))
                {
                    log.AppendLine("RIDE's SensingSystemOpenFace no longer exposes m_analyzeUri; update VHLabOpenFace.");
                    return false;
                }

                var field = typeof(SensingSystemOpenFace).GetField("m_analyzeUri", BindingFlags.Instance | BindingFlags.NonPublic);
                log.AppendLine($"Endpoint wired: {field?.GetValue(system)}");
                return true;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        static byte[] LoadFrame(string imagePath, StringBuilder log)
        {
            if (!string.IsNullOrEmpty(imagePath))
            {
                log.AppendLine($"Image: {imagePath}");
                return File.ReadAllBytes(imagePath);
            }

            // Same capture settings as SensingProcessor: a JPEG frame at webcam resolution.
            var texture = new Texture2D(640, 480, TextureFormat.RGB24, false);
            try
            {
                var pixels = new Color32[640 * 480];
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = new Color32(128, 128, 128, 255);
                texture.SetPixels32(pixels);
                texture.Apply();
                log.AppendLine("Image: blank 640x480 frame (pipeline check, no face expected)");
                return texture.EncodeToJPG(20);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }
    }
}
