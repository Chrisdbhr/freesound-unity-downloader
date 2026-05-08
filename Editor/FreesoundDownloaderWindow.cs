using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using Debug = UnityEngine.Debug;

namespace Moomory.Editor.Freesound
{
    /// <summary>
    /// A robust Unity Editor Tool that allows users to search, preview, crop, and download 
    /// sounds directly from Freesound.org using their public API. Supports visual waveforms,
    /// seamless OAuth 2.0 authentication via proxy, and local FFMPEG integration for lossless cropping.
    /// </summary>
    public class FreesoundDownloaderWindow : EditorWindow
    {
        private const string PrefsAccessToken = "FreesoundTool_Access_Token";
        private const string PrefsDownloadPath = "FreesoundTool_Download_Path";
        private const string PrefsFfmpegPath = "FreesoundTool_FFMPEG_Path";

        private string accessToken = "";
        private string downloadPath = "Assets/";
        public string ffmpegPath = "";
        private bool disableUnityAudio = false;

        private const string PrefsDisableUnityAudio = "FreesoundTool_Disable_Unity_Audio";

        private string searchQuery = "";
        private string searchFilter = "";

        private FreesoundSearchResponse currentResponse;
        private bool isSearching = false;
        private string errorMessage = "";
        private string authMessage = "";

        private int currentPage = 1;
        private const int RESULTS_PER_PAGE = 8;

        private Vector2 scrollPosition;

        // Visuals & Playback
        private Dictionary<int, Texture2D> waveforms = new Dictionary<int, Texture2D>();
        private Dictionary<int, Vector2> cropRanges = new Dictionary<int, Vector2>();

        // Preview Audio
        private AudioSource previewSource;
        private Process ffplayProcess;
        private int currentlyPlayingId = -1;
        private bool isPreviewLoading = false;
        private Dictionary<int, AudioClip> previewCache = new Dictionary<int, AudioClip>();

        private HashSet<UnityWebRequest> activeDownloads = new HashSet<UnityWebRequest>();

        // Tabs
        private int selectedTab = 0;
        private string[] tabNames = new string[] { "Search", "Settings" };

        private bool isPollingAuth = false;

        [Serializable]
        private class AuthPollResponse
        {
            public string status;
            public string access_token;
            public string error;
        }

        [MenuItem("Window/Audio/Freesound Downloader")]
        public static void ShowWindow()
        {
            var window = GetWindow<FreesoundDownloaderWindow>("Freesound Downloader");
            window.minSize = new Vector2(400, 500);
            window.Show();
        }

        private void OnEnable()
        {
            accessToken = EditorPrefs.GetString(PrefsAccessToken, "");
            downloadPath = EditorPrefs.GetString(PrefsDownloadPath, "Assets/");
            ffmpegPath = EditorPrefs.GetString(PrefsFfmpegPath, "");
            disableUnityAudio = EditorPrefs.GetBool(PrefsDisableUnityAudio, false);

            if (string.IsNullOrEmpty(ffmpegPath))
            {
                string resolvedOutput = ResolveFfmpegFromPath();
                if (!string.IsNullOrEmpty(resolvedOutput))
                {
                    ffmpegPath = resolvedOutput;
                    EditorPrefs.SetString(PrefsFfmpegPath, ffmpegPath);
                }
            }

            EditorApplication.update += EditorUpdate;
        }

        private void OnDisable()
        {
            EditorPrefs.SetString(PrefsAccessToken, accessToken);
            EditorPrefs.SetString(PrefsDownloadPath, downloadPath);
            EditorPrefs.SetString(PrefsFfmpegPath, ffmpegPath);
            EditorPrefs.SetBool(PrefsDisableUnityAudio, disableUnityAudio);

            EditorApplication.update -= EditorUpdate;
            StopPreview();
            isPollingAuth = false; // Kill polling loop

            foreach (var req in activeDownloads)
            {
                if (req != null) req.Abort();
            }
            activeDownloads.Clear();
        }

        private string ResolveFfmpegFromPath()
        {
            try
            {
                Process p = new Process();
                p.StartInfo.FileName = "where";
                p.StartInfo.Arguments = "ffmpeg";
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                string output = p.StandardOutput.ReadLine();
                p.WaitForExit();
                if (p.ExitCode == 0 && !string.IsNullOrEmpty(output))
                {
                    return output;
                }
            }
            catch { }
            return "";
        }

        private void EditorUpdate()
        {
            if (previewSource != null && previewSource.isPlaying)
            {
                Repaint(); // force repaint so the playhead moves smoothly
            }
        }

        private void OnGUI()
        {
            selectedTab = GUILayout.Toolbar(selectedTab, tabNames);
            EditorGUILayout.Space();

            if (selectedTab == 0) // Search
            {
                if (string.IsNullOrEmpty(accessToken))
                {
                    EditorGUILayout.HelpBox("You must Authenticate with Freesound before searching.", MessageType.Warning);
                    if (GUILayout.Button("Go to Settings"))
                    {
                        selectedTab = 1;
                    }
                }
                else
                {
                    DrawSearchSection();
                    EditorGUILayout.Space();
                    DrawResultsSection();
                }
            }
            else // Settings
            {
                DrawSettingsSection();
            }
        }

        private void DrawSettingsSection()
        {
            EditorGUILayout.LabelField("Freesound Authentication", EditorStyles.boldLabel);

            // Seamless OAuth Setup
            EditorGUILayout.BeginHorizontal();
            if (string.IsNullOrEmpty(accessToken))
            {
                Color oldColor = GUI.backgroundColor;
                if (isPollingAuth)
                {
                    GUI.backgroundColor = new Color(1f, 0.4f, 0.4f); // Red
                    if (GUILayout.Button("Cancel Login Attempt", GUILayout.Height(30)))
                    {
                        isPollingAuth = false;
                        authMessage = "Login cancelled.";
                    }
                }
                else
                {
                    GUI.backgroundColor = new Color(0.4f, 1f, 0.4f); // Green
                    if (GUILayout.Button("Authenticate Account", GUILayout.Height(30)))
                    {
                        StartOAuthFlow();
                    }
                }
                GUI.backgroundColor = oldColor;
            }
            else
            {
                EditorGUILayout.LabelField("Status: Authenticated \u2714", EditorStyles.boldLabel, GUILayout.Width(150));
                if (GUILayout.Button("Log Out", GUILayout.Width(100)))
                {
                    accessToken = "";
                    authMessage = "";
                    EditorPrefs.SetString(PrefsAccessToken, "");
                }
            }
            EditorGUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(authMessage))
            {
                EditorGUILayout.HelpBox(authMessage, MessageType.Info);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Local Paths", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            downloadPath = EditorGUILayout.TextField("Download Path", downloadPath);
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetString(PrefsDownloadPath, downloadPath);
            }
            if (GUILayout.Button("Browse", GUILayout.Width(70)))
            {
                string path = EditorUtility.OpenFolderPanel("Select Download Folder", Application.dataPath, "");
                if (!string.IsNullOrEmpty(path))
                {
                    if (path.StartsWith(Application.dataPath))
                    {
                        path = "Assets" + path.Substring(Application.dataPath.Length);
                    }
                    downloadPath = path;
                    EditorPrefs.SetString(PrefsDownloadPath, downloadPath);
                }
            }
            EditorGUILayout.EndHorizontal();

            // FFMPEG Section
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            ffmpegPath = EditorGUILayout.TextField("FFMPEG Path", ffmpegPath);
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetString(PrefsFfmpegPath, ffmpegPath);
            }
            if (GUILayout.Button("Find", GUILayout.Width(50)))
            {
                string path = EditorUtility.OpenFilePanel("Locate FFMPEG", "", "exe");
                if (!string.IsNullOrEmpty(path))
                {
                    ffmpegPath = path;
                    EditorPrefs.SetString(PrefsFfmpegPath, ffmpegPath);
                }
            }
            if (GUILayout.Button("Auto Find from Env", GUILayout.Width(130)))
            {
                string path = ResolveFfmpegFromPath();
                if (!string.IsNullOrEmpty(path))
                {
                    ffmpegPath = path;
                    EditorPrefs.SetString(PrefsFfmpegPath, ffmpegPath);
                }
                else
                {
                    EditorUtility.DisplayDialog("FFMPEG", "Could not find FFMPEG in system PATH.", "OK");
                }
            }
            if (GUILayout.Button("Install (Win)", GUILayout.Width(90)))
            {
                InstallFfmpegWindows();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUI.BeginChangeCheck();
            disableUnityAudio = EditorGUILayout.Toggle("Disable Unity Audio", disableUnityAudio);
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetBool(PrefsDisableUnityAudio, disableUnityAudio);
            }
            if (disableUnityAudio)
            {
                EditorGUILayout.HelpBox("Unity Audio disabled. Previews will use ffplay (FFMPEG).", MessageType.Info);
            }
        }

        private async void StartOAuthFlow()
        {
            if (isPollingAuth) return; // Already polling

            isPollingAuth = true;
            string sessionId = System.Guid.NewGuid().ToString();

            authMessage = "Waiting for browser authorization. Check your browser!";

            // Direct user to freesound-api.nullcomma.com Proxy
            string authUrl = $"https://freesound-api.nullcomma.com/login?session={sessionId}";
            Application.OpenURL(authUrl);

            await PollForAccessToken(sessionId);
        }

        private async Task PollForAccessToken(string sessionId)
        {
            int maxAttempts = 150; // roughly 5 minutes at 2 seconds per attempt
            int attempts = 0;

            while (isPollingAuth && attempts < maxAttempts)
            {
                await Task.Delay(2000);
                if (!isPollingAuth) break;

                try
                {
                    using (UnityWebRequest req = UnityWebRequest.Get($"https://freesound-api.nullcomma.com/status?session={sessionId}"))
                    {
                        var op = req.SendWebRequest();
                        while (!op.isDone) await Task.Delay(50);

                        if (req.result == UnityWebRequest.Result.Success)
                        {
                            var response = JsonUtility.FromJson<AuthPollResponse>(req.downloadHandler.text);

                            if (response.status == "ready" && !string.IsNullOrEmpty(response.access_token))
                            {
                                accessToken = response.access_token;
                                EditorPrefs.SetString(PrefsAccessToken, accessToken);
                                authMessage = "Authentication completed seamlessly!";
                                isPollingAuth = false;
                                Repaint();
                                return;
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("Poll error: " + e.Message);
                }

                attempts++;
            }

            if (isPollingAuth)
            {
                authMessage = "Authentication timed out. Please try again.";
                isPollingAuth = false;
            }
        }

        private void DrawSearchSection()
        {
            EditorGUILayout.LabelField("Search Freesound", EditorStyles.boldLabel);

            // Search Query textfield mapped to Keyboard Enter
            GUI.SetNextControlName("SearchField");
            searchQuery = EditorGUILayout.TextField("Query", searchQuery);

            if (Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter))
            {
                if (GUI.GetNameOfFocusedControl() == "SearchField" && !string.IsNullOrEmpty(searchQuery) && !isSearching)
                {
                    currentPage = 1;
                    PerformSearch();
                    Event.current.Use(); // Consume the event so it stops propagating
                    GUIUtility.ExitGUI();
                }
            }

            // Filter Tooltip
            string filterTooltip = "Filter options:\n- tag:loop\n- duration:[0.0 TO 10.0]\n- username:joebloggs\n- bpm:[100 TO 120]\n- is_loopable:true\n- type:wav\n- channels:2\n- ac_tonality:C";
            var filterContent = new GUIContent("Filter", filterTooltip);
            searchFilter = EditorGUILayout.TextField(filterContent, searchFilter);

            EditorGUI.BeginDisabledGroup(string.IsNullOrEmpty(searchQuery) || isSearching);
            if (GUILayout.Button("Search", GUILayout.Height(30)))
            {
                currentPage = 1;
                PerformSearch();
                GUI.FocusControl(null); // Remove focus to hide cursor
                GUIUtility.ExitGUI();
            }
            EditorGUI.EndDisabledGroup();

            if (!string.IsNullOrEmpty(errorMessage))
            {
                EditorGUILayout.HelpBox(errorMessage, MessageType.Error);
            }
        }

        private void DrawResultsSection()
        {
            if (isSearching)
            {
                EditorGUILayout.LabelField("Searching...", EditorStyles.centeredGreyMiniLabel);
                return;
            }

            if (currentResponse == null || currentResponse.results == null) return;

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField($"Results: {currentResponse.count} (Page {currentPage})", EditorStyles.boldLabel);

            EditorGUI.BeginDisabledGroup(string.IsNullOrEmpty(currentResponse.previous));
            if (GUILayout.Button("< Prev", GUILayout.Width(60)))
            {
                currentPage--;
                PerformSearch();
                GUIUtility.ExitGUI();
            }
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(string.IsNullOrEmpty(currentResponse.next));
            if (GUILayout.Button("Next >", GUILayout.Width(60)))
            {
                currentPage++;
                PerformSearch();
                GUIUtility.ExitGUI();
            }
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.EndHorizontal();

            scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition);

            foreach (var sound in currentResponse.results)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);

                string formatText = !string.IsNullOrEmpty(sound.type) ? $" [{sound.type.ToUpper()}]" : "";
                EditorGUILayout.LabelField($"{sound.name} ({sound.duration:F1}s){formatText}", EditorStyles.boldLabel);

                string tagsStr = sound.tags != null ? string.Join(", ", sound.tags) : "";
                EditorGUILayout.LabelField(tagsStr, EditorStyles.wordWrappedLabel);

                // Waveform drawing
                if (waveforms.TryGetValue(sound.id, out Texture2D waveTex) && waveTex != null)
                {
                    GUIContent waveContent = new GUIContent("", "Left Click: Set Start Cut\nRight Click: Set End Cut");
                    Rect rect = GUILayoutUtility.GetRect(waveContent, GUIStyle.none, GUILayout.Height(60), GUILayout.ExpandWidth(true));
                    GUI.Label(rect, waveContent);
                    GUI.DrawTexture(rect, waveTex, ScaleMode.StretchToFill);

                    if (!cropRanges.ContainsKey(sound.id)) cropRanges[sound.id] = new Vector2(0f, 1f);
                    Vector2 crop = cropRanges[sound.id];

                    Event evt = Event.current;
                    if (evt.type == EventType.MouseDown && rect.Contains(evt.mousePosition))
                    {
                        float clickedRatio = (evt.mousePosition.x - rect.x) / rect.width;
                        if (evt.button == 0) // Left click (Start)
                        {
                            crop.x = Mathf.Clamp(clickedRatio, 0f, 1f);
                            if (crop.x > crop.y) { float temp = crop.x; crop.x = crop.y; crop.y = temp; }
                            cropRanges[sound.id] = crop;
                            evt.Use();
                            Repaint();
                        }
                        else if (evt.button == 1) // Right click (End)
                        {
                            crop.y = Mathf.Clamp(clickedRatio, 0f, 1f);
                            if (crop.y < crop.x) { float temp = crop.y; crop.y = crop.x; crop.x = temp; }
                            cropRanges[sound.id] = crop;
                            evt.Use();
                            Repaint();
                        }
                    }

                    // Draw semi-transparent dark overlay for cropped out sections
                    if (crop.x > 0f)
                    {
                        Rect startOverlay = new Rect(rect.x, rect.y, rect.width * crop.x, rect.height);
                        EditorGUI.DrawRect(startOverlay, new Color(0, 0, 0, 0.65f));
                    }
                    if (crop.y < 1f)
                    {
                        float startX = rect.x + (rect.width * crop.y);
                        Rect endOverlay = new Rect(startX, rect.y, rect.width * (1f - crop.y), rect.height);
                        EditorGUI.DrawRect(endOverlay, new Color(0, 0, 0, 0.65f));
                    }

                    // Draw boundary lines
                    if (crop.x > 0f) EditorGUI.DrawRect(new Rect(rect.x + (rect.width * crop.x), rect.y, 1, rect.height), Color.cyan);
                    if (crop.y < 1f) EditorGUI.DrawRect(new Rect(rect.x + (rect.width * crop.y), rect.y, 1, rect.height), Color.cyan);

                    // If playing, draw playhead
                    if (currentlyPlayingId == sound.id && ((previewSource != null && previewSource.isPlaying) || (ffplayProcess != null && !ffplayProcess.HasExited)))
                    {
                        float progress = 0f;
                        if (previewSource != null && previewSource.isPlaying && previewSource.clip != null)
                        {
                            progress = previewSource.time / previewSource.clip.length;
                        }
                        
                        if (progress > 0)
                        {
                            float playheadX = rect.x + (progress * rect.width);
                            Rect playheadRect = new Rect(playheadX, rect.y, 2, rect.height);
                            EditorGUI.DrawRect(playheadRect, Color.red);
                        }
                    }
                }

                // Cropping MinMaxSlider
                if (!cropRanges.ContainsKey(sound.id)) cropRanges[sound.id] = new Vector2(0f, 1f);
                Vector2 localCrop = cropRanges[sound.id];

                EditorGUILayout.BeginHorizontal();
                GUIContent cropLabelContent = new GUIContent("Crop Range:", "Left Click on Waveform: Set Start Cut\nRight Click on Waveform: Set End Cut");
                EditorGUILayout.LabelField(cropLabelContent, GUILayout.Width(75));
                float startRatio = localCrop.x;
                float endRatio = localCrop.y;
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.MinMaxSlider(ref startRatio, ref endRatio, 0f, 1f);
                if (EditorGUI.EndChangeCheck())
                {
                    localCrop.x = startRatio;
                    localCrop.y = endRatio;
                    cropRanges[sound.id] = localCrop;
                }
                EditorGUILayout.LabelField($"{startRatio * sound.duration:F1}s - {endRatio * sound.duration:F1}s", GUILayout.Width(90));
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();

                // Play / Stop Buttons
                bool isPlayingThis = (currentlyPlayingId == sound.id && ((previewSource != null && previewSource.isPlaying) || (ffplayProcess != null && !ffplayProcess.HasExited)));
                if (isPlayingThis)
                {
                    if (GUILayout.Button("Stop", GUILayout.Width(80)))
                    {
                        StopPreview();
                    }
                }
                else
                {
                    EditorGUI.BeginDisabledGroup(isPreviewLoading);
                    if (GUILayout.Button("Play Preview", GUILayout.Width(80)))
                    {
                        PlayPreview(sound);
                    }
                    EditorGUI.EndDisabledGroup();
                }

                if (GUILayout.Button("Download Full Quality"))
                {
                    DownloadSound(sound, "Original");
                }
                if (sound.previews != null && !string.IsNullOrEmpty(sound.previews.preview_hq_ogg) && GUILayout.Button("Download HQ OGG", GUILayout.Width(135)))
                {
                    DownloadSound(sound, "HQ_OGG");
                }
                if (sound.previews != null && !string.IsNullOrEmpty(sound.previews.preview_lq_mp3) && GUILayout.Button("Download LQ MP3", GUILayout.Width(135)))
                {
                    DownloadSound(sound, "LQ_MP3");
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.EndVertical();
                EditorGUILayout.Space();
            }

            EditorGUILayout.EndScrollView();
        }

        private async void PerformSearch()
        {
            if (string.IsNullOrEmpty(accessToken)) return;

            StopPreview();
            isSearching = true;
            errorMessage = "";
            currentResponse = null;
            waveforms.Clear();
            cropRanges.Clear();

            foreach (var clip in previewCache.Values) { if (clip != null) DestroyImmediate(clip); }
            previewCache.Clear();

            string escapedQuery = UnityWebRequest.EscapeURL(searchQuery);
            string escapedFilter = UnityWebRequest.EscapeURL(searchFilter);

            string url = $"https://freesound.org/apiv2/search/text/?query={escapedQuery}&fields=id,name,tags,previews,images,duration,type&page_size={RESULTS_PER_PAGE}&page={currentPage}";

            if (!string.IsNullOrEmpty(searchFilter))
            {
                url += $"&filter={escapedFilter}";
            }

            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("Authorization", "Bearer " + accessToken);

                var asyncOp = req.SendWebRequest();
                while (!asyncOp.isDone) await Task.Delay(50);

#if UNITY_2020_1_OR_NEWER
                if (req.result != UnityWebRequest.Result.Success)
#else
                if (req.isNetworkError || req.isHttpError)
#endif
                {
                    errorMessage = "Error searching: " + req.error;
                }
                else
                {
                    string json = req.downloadHandler.text;
                    json = json.Replace("\"preview-lq-mp3\"", "\"preview_lq_mp3\"")
                               .Replace("\"preview-hq-mp3\"", "\"preview_hq_mp3\"")
                               .Replace("\"preview-lq-ogg\"", "\"preview_lq_ogg\"")
                               .Replace("\"preview-hq-ogg\"", "\"preview_hq_ogg\"")
                               .Replace("\"waveform_m\"", "\"waveform_m\"")
                               .Replace("\"waveform_l\"", "\"waveform_l\"");

                    try
                    {
                        currentResponse = JsonUtility.FromJson<FreesoundSearchResponse>(json);
                        LoadWaveformsBackground(currentResponse);
                    }
                    catch (System.Exception e)
                    {
                        errorMessage = "Error parsing response: " + e.Message;
                    }
                }
            }

            isSearching = false;
            Repaint();
        }

        private async void LoadWaveformsBackground(FreesoundSearchResponse response)
        {
            if (response == null || response.results == null) return;

            foreach (var sound in response.results)
            {
                if (sound.images != null && !string.IsNullOrEmpty(sound.images.waveform_m))
                {
                    using (UnityWebRequest req = UnityWebRequestTexture.GetTexture(sound.images.waveform_m))
                    {
                        var op = req.SendWebRequest();
                        while (!op.isDone) await Task.Delay(50);

#if UNITY_2020_1_OR_NEWER
                        if (req.result == UnityWebRequest.Result.Success)
#else
                        if (!req.isNetworkError && !req.isHttpError)
#endif
                        {
                            Texture2D tex = DownloadHandlerTexture.GetContent(req);
                            waveforms[sound.id] = tex;
                            Repaint();
                        }
                    }
                }
            }
        }

        private void StopPreview()
        {
            if (previewSource != null)
            {
                if (previewSource.isPlaying) previewSource.Stop();
                DestroyImmediate(previewSource.gameObject);
                previewSource = null;
            }

            if (ffplayProcess != null)
            {
                try
                {
                    if (!ffplayProcess.HasExited) ffplayProcess.Kill();
                }
                catch { }
                ffplayProcess = null;
            }

            currentlyPlayingId = -1;
            isPreviewLoading = false;
        }

        private async void PlayPreview(FreesoundSound sound)
        {
            StopPreview();

            if (sound.previews == null || string.IsNullOrEmpty(sound.previews.preview_hq_ogg)) return;

            isPreviewLoading = true;
            currentlyPlayingId = sound.id;

            if (disableUnityAudio)
            {
                string ffplayPath = GetFfplayPath();
                if (string.IsNullOrEmpty(ffplayPath))
                {
                    Debug.LogError("[Freesound] ffplay not found. Please check your FFMPEG path settings.");
                    isPreviewLoading = false;
                    return;
                }

                float start = 0f;
                float duration = sound.duration;
                if (cropRanges.TryGetValue(sound.id, out Vector2 crop))
                {
                    start = crop.x * sound.duration;
                    duration = (crop.y - crop.x) * sound.duration;
                }

                string args = $"-nodisp -autoexit -ss {start.ToString(System.Globalization.CultureInfo.InvariantCulture)} -t {duration.ToString(System.Globalization.CultureInfo.InvariantCulture)} -i \"{sound.previews.preview_hq_ogg}\"";

                try
                {
                    ffplayProcess = new Process();
                    ffplayProcess.StartInfo.FileName = ffplayPath;
                    ffplayProcess.StartInfo.Arguments = args;
                    ffplayProcess.StartInfo.UseShellExecute = false;
                    ffplayProcess.StartInfo.CreateNoWindow = true;
                    ffplayProcess.Start();
                }
                catch (Exception e)
                {
                    Debug.LogError("[Freesound] Failed to start ffplay: " + e.Message);
                }

                isPreviewLoading = false;
                return;
            }

            AudioClip clipToPlay = null;

            if (previewCache.TryGetValue(sound.id, out AudioClip cachedClip) && cachedClip != null)
            {
                clipToPlay = cachedClip;
            }
            else
            {
                using (UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(sound.previews.preview_hq_ogg, AudioType.OGGVORBIS))
                {
                    var op = req.SendWebRequest();
                    while (!op.isDone) await Task.Delay(50);

                    if (currentlyPlayingId != sound.id) return; // User clicked play on another one

#if UNITY_2020_1_OR_NEWER
                    if (req.result == UnityWebRequest.Result.Success)
#else
                    if (!req.isNetworkError && !req.isHttpError)
#endif
                    {
                        clipToPlay = DownloadHandlerAudioClip.GetContent(req);
                        previewCache[sound.id] = clipToPlay;
                    }
                }
            }

            if (clipToPlay != null)
            {
                GameObject go = EditorUtility.CreateGameObjectWithHideFlags("FreesoundPreviewAudio", HideFlags.HideAndDontSave);
                previewSource = go.AddComponent<AudioSource>();
                previewSource.clip = clipToPlay;

                float endRatio = 1f;
                // Respect crop ranges
                if (cropRanges.TryGetValue(sound.id, out Vector2 crop))
                {
                    previewSource.time = crop.x * clipToPlay.length;
                    endRatio = crop.y;
                }

                previewSource.Play();

                // Stop playing automatically if we surpass crop end
                MonitorPlayback(clipToPlay.length, endRatio);
            }

            isPreviewLoading = false;
        }

        private async void MonitorPlayback(float clipLength, float endRatio)
        {
            while (previewSource != null && previewSource.isPlaying)
            {
                if ((previewSource.time / clipLength) >= endRatio)
                {
                    StopPreview();
                    return;
                }
                await Task.Delay(50);
            }
        }

        private async void DownloadSound(FreesoundSound sound, string quality)
        {
            string url = "";
            string extension = "";

            if (quality == "Original")
            {
                if (string.IsNullOrEmpty(accessToken)) return;
                url = $"https://freesound.org/apiv2/sounds/{sound.id}/download/";
                extension = string.IsNullOrEmpty(sound.type) ? ".wav" : "." + sound.type.ToLower();
            }
            else if (quality == "HQ_OGG")
            {
                url = sound.previews.preview_hq_ogg;
                extension = ".ogg";
            }
            else if (quality == "LQ_MP3")
            {
                url = sound.previews.preview_lq_mp3;
                extension = ".mp3";
            }

            if (string.IsNullOrEmpty(url)) return;

            string safeName = SanitizeIdentifier(sound.name);
            string origPath = Path.Combine(downloadPath, $"{sound.id}_{safeName}_orig{extension}");
            string finalPath = Path.Combine(downloadPath, $"{sound.id}_{safeName}{extension}");

            string absOrigPath = GetAbsolutePath(origPath);
            string absFinalPath = GetAbsolutePath(finalPath);

            Directory.CreateDirectory(Path.GetDirectoryName(absOrigPath));

            bool isCropped = false;
            float startTimestamp = 0f;
            float endTimestamp = sound.duration;

            if (cropRanges.TryGetValue(sound.id, out Vector2 crop))
            {
                if (crop.x > 0.01f || crop.y < 0.99f)
                {
                    isCropped = true;
                    startTimestamp = crop.x * sound.duration;
                    endTimestamp = crop.y * sound.duration;
                }
            }

            try
            {
                EditorUtility.DisplayProgressBar("Freesound", $"Downloading {(isCropped ? "and cropping " : "")}{sound.name}...", 0f);

                string targetDownloadPath = isCropped ? absOrigPath : absFinalPath;

                using (UnityWebRequest req = UnityWebRequest.Get(url))
                {
                    if (quality == "Original")
                    {
                        req.SetRequestHeader("Authorization", "Bearer " + accessToken);
                    }

                    var handler = new DownloadHandlerFile(targetDownloadPath) { removeFileOnAbort = true };
                    req.downloadHandler = handler;

                    activeDownloads.Add(req);
                    var asyncOp = req.SendWebRequest();
                    while (!asyncOp.isDone)
                    {
                        EditorUtility.DisplayProgressBar("Freesound", $"Downloading {sound.name}...", req.downloadProgress);
                        await Task.Delay(50);
                    }
                    activeDownloads.Remove(req);

#if UNITY_2020_1_OR_NEWER
                    if (req.result != UnityWebRequest.Result.Success)
#else
                    if (req.isNetworkError || req.isHttpError)
#endif
                    {
                        EditorUtility.DisplayDialog("Error", "Failed to download sound: " + req.error, "OK");
                        return;
                    }
                }

                if (isCropped)
                {
                    EditorUtility.DisplayProgressBar("Freesound", $"Cropping {sound.name} with ffmpeg...", 1f);
                    await CropWithFfmpeg(absOrigPath, absFinalPath, startTimestamp, endTimestamp);

                    // Cleanup original uncropped file
                    if (File.Exists(absOrigPath)) File.Delete(absOrigPath);
                    if (File.Exists(absOrigPath + ".meta")) File.Delete(absOrigPath + ".meta");
                }

                Debug.Log($"[Freesound] Downloaded to {finalPath}");
                AssetDatabase.Refresh();
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private async Task CropWithFfmpeg(string inputPath, string outputPath, float startTime, float endTime)
        {
            string execPath = GetEffectiveFfmpegPath();
            if (string.IsNullOrEmpty(execPath))
            {
                // Fallback to no crop if FFMPEG is missing
                File.Copy(inputPath, outputPath, true);
                Debug.LogWarning("FFMPEG not found. Downloading the full uncropped file instead.");
                return;
            }

            string args = $"-y -i \"{inputPath}\" -ss {startTime.ToString(System.Globalization.CultureInfo.InvariantCulture)} -to {endTime.ToString(System.Globalization.CultureInfo.InvariantCulture)} \"{outputPath}\"";

            await Task.Run(() =>
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(execPath, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    Process p = new Process { StartInfo = psi };
                    string output = "";
                    string error = "";

                    p.OutputDataReceived += (s, e) => { if (e.Data != null) output += e.Data + "\n"; };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) error += e.Data + "\n"; };

                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();

                    p.WaitForExit();

                    if (p.ExitCode != 0)
                    {
                        Debug.LogError($"FFMPEG crop failed (Exit Code {p.ExitCode}).\nError:\n{error}\nOutput:\n{output}");
                    }
                    else
                    {
                        Debug.Log($"FFMPEG crop success!\nLog:\n{error}");
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError("Error running FFMPEG: " + ex.Message);
                }
            });
        }

        private string GetEffectiveFfmpegPath()
        {
            if (!string.IsNullOrEmpty(ffmpegPath) && File.Exists(ffmpegPath)) return ffmpegPath;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("ffmpeg", "-version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process p = Process.Start(psi);
                p.WaitForExit();
                if (p.ExitCode == 0) return "ffmpeg";
            }
            catch { /* Not in path */ }

            return null;
        }

        private async void InstallFfmpegWindows()
        {
            try
            {
                EditorUtility.DisplayProgressBar("FFMPEG", "Installing FFMPEG locally (this may take a moment)...", 0f);
                string url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

                string downloadDir = Path.Combine(Application.temporaryCachePath, "FfmpegInstall");
                Directory.CreateDirectory(downloadDir);

                string zipPath = Path.Combine(downloadDir, "ffmpeg.zip");

                using (UnityWebRequest req = UnityWebRequest.Get(url))
                {
                    var handler = new DownloadHandlerFile(zipPath);
                    req.downloadHandler = handler;

                    var asyncOp = req.SendWebRequest();
                    while (!asyncOp.isDone)
                    {
                        EditorUtility.DisplayProgressBar("FFMPEG", "Downloading FFMPEG package...", req.downloadProgress);
                        await Task.Delay(50);
                    }

#if UNITY_2020_1_OR_NEWER
                    if (req.result != UnityWebRequest.Result.Success)
#else
                    if (req.isNetworkError || req.isHttpError)
#endif
                    {
                        EditorUtility.DisplayDialog("Error", "Failed to download FFMPEG", "OK");
                        return;
                    }
                }

                EditorUtility.DisplayProgressBar("FFMPEG", "Extracting FFMPEG...", 1f);

                string binDestDir = Path.Combine(Application.dataPath, "Editor/FreesoundTool/ffmpeg");
                Directory.CreateDirectory(binDestDir);

                string extractCmd = $"Expand-Archive -Path '{zipPath}' -DestinationPath '{downloadDir}' -Force";
                ProcessStartInfo psi = new ProcessStartInfo("powershell", $"-Command \"{extractCmd}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process p = Process.Start(psi);
                while (!p.HasExited) await Task.Delay(50);

                string[] exes = Directory.GetFiles(downloadDir, "ffmpeg.exe", SearchOption.AllDirectories);
                if (exes.Length > 0)
                {
                    string targetExe = Path.Combine(binDestDir, "ffmpeg.exe");
                    File.Copy(exes[0], targetExe, true);

                    ffmpegPath = targetExe;
                    EditorPrefs.SetString(PrefsFfmpegPath, ffmpegPath);
                    Debug.Log($"[Freesound] FFMPEG installed to {targetExe}");
                    AssetDatabase.Refresh();
                }
                else
                {
                    Debug.LogError("Failed to find ffmpeg.exe inside the extracted zip.");
                }

                try { Directory.Delete(downloadDir, true); } catch { }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private string GetFfplayPath()
        {
            string baseFfmpeg = GetEffectiveFfmpegPath();
            if (string.IsNullOrEmpty(baseFfmpeg)) return null;

            if (baseFfmpeg == "ffmpeg") return "ffplay"; // Assume in path

            string dir = Path.GetDirectoryName(baseFfmpeg);
            string ffplay = Path.Combine(dir, "ffplay.exe");
            if (File.Exists(ffplay)) return ffplay;
            
            return null;
        }

        private string GetAbsolutePath(string localPath)
        {
            if (localPath.StartsWith("Assets"))
            {
                return Path.Combine(Application.dataPath, localPath.Substring(7));
            }
            return localPath;
        }

        private string SanitizeIdentifier(string name)
        {
            string invalidChars = Regex.Escape(new string(Path.GetInvalidFileNameChars()));
            string invalidRegStr = string.Format(@"([{0}]*\.+$)|([{0}]+)", invalidChars);
            string sanitized = Regex.Replace(name, invalidRegStr, "_");
            return sanitized.Trim();
        }
    }
}
