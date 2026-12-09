using System;
using System.Collections;
using System.Reflection;
using Ride;
using Ride.Sensing;
using UnityEngine;
using UnityEngine.Networking;

namespace VHLab
{
    /// <summary>
    /// Connects RIDE's <see cref="SensingSystemOpenFace"/> to the local OpenFace 3 service
    /// (deploy/services, profile "openface") and reports whether that service is reachable.
    /// </summary>
    /// <remarks>
    /// The endpoint is a private serialized field in RIDE with no RideConfig entry. It can be
    /// overridden per machine with the command-line argument <c>-openFaceUrl</c> or the
    /// environment variable <c>VHLAB_OPENFACE_URL</c>, both pointing at the /analyze route.
    /// </remarks>
    public static class VHLabOpenFace
    {
        public const string DefaultAnalyzeUri = "http://127.0.0.1:5101/analyze";
        public const string CommandLineArgument = "-openFaceUrl";
        public const string EnvironmentVariable = "VHLAB_OPENFACE_URL";
        public const string StartCommand = "scripts/macos/ride-services.sh up openface";

        public enum ServiceState { Unknown, Checking, Ready, Loading, Offline }

        /// <summary>Last known service state, updated by <see cref="CheckHealth"/>.</summary>
        public static ServiceState State { get; private set; } = ServiceState.Unknown;

        /// <summary>Human-readable detail for <see cref="State"/> (device, error).</summary>
        public static string StateDetail { get; private set; } = string.Empty;

        /// <summary>The /analyze URL in use.</summary>
        public static string AnalyzeUri { get; private set; } = DefaultAnalyzeUri;

        /// <summary>
        /// Local sensing services run beside desktop players and the Editor only.
        /// </summary>
        public static bool IsSupported =>
            Application.isEditor || (!RideUtils.IsAndroid() && !RideUtils.IsIOS() && !RideUtils.IsWebGL());

        /// <summary>
        /// Resolves the /analyze URL from the command line, then the environment, then the default.
        /// </summary>
        public static string ResolveAnalyzeUri()
        {
            string[] arguments = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(arguments, CommandLineArgument);
            if (index >= 0 && index + 1 < arguments.Length && IsHttpUrl(arguments[index + 1]))
                return arguments[index + 1];

            string fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
            if (IsHttpUrl(fromEnvironment))
                return fromEnvironment.Trim();

            return DefaultAnalyzeUri;
        }

        /// <summary>
        /// Points <paramref name="system"/> at the resolved OpenFace endpoint.
        /// </summary>
        /// <returns>False when the RIDE field could not be set; the system keeps its own default.</returns>
        public static bool Configure(SensingSystemOpenFace system)
        {
            AnalyzeUri = ResolveAnalyzeUri();
            if (system == null)
                return false;

            FieldInfo field = typeof(SensingSystemOpenFace).GetField("m_analyzeUri",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(string))
            {
                Debug.LogWarning("[VHLab] Could not configure the OpenFace endpoint; RIDE's default is used.");
                return false;
            }

            field.SetValue(system, AnalyzeUri);
            Debug.Log($"[VHLab] OpenFace endpoint: {AnalyzeUri}");
            return true;
        }

        /// <summary>The service's health URL, derived from the /analyze URL.</summary>
        public static string HealthUri
        {
            get
            {
                string uri = AnalyzeUri.TrimEnd('/');
                const string analyze = "/analyze";
                if (uri.EndsWith(analyze, StringComparison.OrdinalIgnoreCase))
                    uri = uri.Substring(0, uri.Length - analyze.Length);
                return uri + "/health";
            }
        }

        /// <summary>
        /// Queries GET /health once and updates <see cref="State"/>.
        /// </summary>
        public static IEnumerator CheckHealth()
        {
            State = ServiceState.Checking;
            StateDetail = string.Empty;

            using var request = UnityWebRequest.Get(HealthUri);
            request.timeout = 3;
            yield return request.SendWebRequest();

            // The service answers 503 with a JSON body while its models load or after a load error.
            bool answered = request.result == UnityWebRequest.Result.Success
                || (request.result == UnityWebRequest.Result.ProtocolError && request.responseCode == 503);
            if (!answered)
            {
                State = ServiceState.Offline;
                StateDetail = request.error;
                yield break;
            }

            HealthResponse health = null;
            try
            {
                health = JsonUtility.FromJson<HealthResponse>(request.downloadHandler.text);
            }
            catch (ArgumentException)
            {
            }

            if (health != null && health.ok)
            {
                State = ServiceState.Ready;
                StateDetail = health.device ?? string.Empty;
            }
            else if (health != null && health.state == "error")
            {
                State = ServiceState.Offline;
                StateDetail = "model load failed, see the service logs";
            }
            else
            {
                State = ServiceState.Loading;
                StateDetail = health != null && !string.IsNullOrEmpty(health.state) ? health.state : "starting";
            }
        }

        /// <summary>One-line status for debug menus.</summary>
        public static string StatusLine
        {
            get
            {
                switch (State)
                {
                    case ServiceState.Ready: return $"OpenFace: ready ({StateDetail})";
                    case ServiceState.Loading: return $"OpenFace: starting ({StateDetail})";
                    case ServiceState.Checking: return "OpenFace: checking...";
                    case ServiceState.Offline: return "OpenFace: offline";
                    default: return "OpenFace: not checked";
                }
            }
        }

        static bool IsHttpUrl(string value) =>
            !string.IsNullOrWhiteSpace(value)
            && Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        [Serializable]
        class HealthResponse
        {
            public bool ok;
            public string state;
            public string device;
        }
    }
}
