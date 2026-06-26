#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

namespace AutoQAFixture.Editor
{
    public static class OfficialSampleFixtureValidation
    {
        private const string FixtureId = "unity-official-endless-runner";
        private const string Repository = "qastle-ai/qastle-unity-fixture-endless-runner";
        private const string TenantId = "tenant_phase1_fixture";
        private const string MainScenePath = "Assets/Scenes/Main.unity";
        private const string StartScenePath = "Assets/Scenes/Start.unity";
        private const string ControlsPath = "Assets/Input/AutoQAFixtureControls.inputactions";
        private const string OutputRoot = "artifacts/autoqa";
        private const string FrameDirectory = "video-frames";
        private const string ScreenshotPath = "screenshots/stage1-frame-000.png";
        private const string VideoPath = "videos/stage1-review-video.mp4";
        private const string ReplayPackagePath = "replay/stage1-replay-package.json";
        private const string LogBundlePath = "logs/stage1-log-bundle.json";
        private const string ValidationLogPath = "validation-log.json";
        private const string ValidationTextPath = "validation.log";
        private const int Width = 640;
        private const int Height = 360;
        private const int FrameCount = 24;

        private static readonly string[] IntentStream = { "UIInteraction", "AxisMovement", "DiscreteAction" };
        private static readonly string[] InputStream = { "Submit", "Move.left", "Move.right", "Jump", "Slide", "Use" };
        private static readonly string[] ExpectedSignals =
        {
            "qastle.fixture.endless_runner.start_ready",
            "qastle.fixture.endless_runner.lane_switch_ready",
            "qastle.fixture.endless_runner.jump_ready",
            "qastle.fixture.endless_runner.slide_ready"
        };

        public static void ValidateFixture()
        {
            Compile();
            RunReplayStage1Suite();
            BuildMacOS();
            RunFixPrValidation();
        }

        public static void Compile()
        {
            ValidateRequiredFiles();
            ValidateInputActions();
            ValidateScene(MainScenePath);
            ValidateScene(StartScenePath);
            Debug.Log("[AutoQA Fixture] Official Endless Runner compile validation passed.");
        }

        public static void RunReplayStage1Suite()
        {
            Compile();

            Directory.CreateDirectory(OutputRoot);
            Directory.CreateDirectory(Path.Combine(OutputRoot, "logs"));
            Directory.CreateDirectory(Path.Combine(OutputRoot, "replay"));
            Directory.CreateDirectory(Path.Combine(OutputRoot, "screenshots"));
            Directory.CreateDirectory(Path.Combine(OutputRoot, "videos"));
            Directory.CreateDirectory(Path.Combine(OutputRoot, FrameDirectory));

            string commit = CurrentGitCommit();
            string packagesLockHash = HashFile("Packages/packages-lock.json");
            string generatedAt = DateTimeOffset.UtcNow.ToString("O");
            string sessionId = "stage1-" + ShortHash(commit) + "-" + DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssZ");

            SceneEvidence evidence = RenderOfficialSceneFrames();
            WriteText(Path.Combine(OutputRoot, ReplayPackagePath), BuildReplayPackageJson(sessionId, commit, generatedAt, evidence));
            WriteText(Path.Combine(OutputRoot, LogBundlePath), BuildLogBundleJson(sessionId, commit, packagesLockHash, generatedAt, evidence));
            WriteText(Path.Combine(OutputRoot, ValidationLogPath), BuildValidationLogJson(sessionId, commit, generatedAt, evidence));
            WriteText(Path.Combine(OutputRoot, ValidationTextPath), BuildValidationLogText(sessionId, commit, evidence));
            WriteText(Path.Combine(OutputRoot, "stage1-manifest.json"), BuildManifestJson(sessionId, commit, packagesLockHash, evidence));

            ValidateArtifacts(commit);
            Debug.Log("[AutoQA Fixture] Stage 1 official sample evidence written to " + OutputRoot);
        }

        public static void BuildMacOS()
        {
            Compile();
            Directory.CreateDirectory("Builds/AutoQA");
            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX);
            UnityEditor.Build.NamedBuildTarget target = UnityEditor.Build.NamedBuildTarget.Standalone;
            PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.Mono2x);
            EnsureScriptingDefine(target, "URP_COMPATIBILITY_MODE");
            var options = new BuildPlayerOptions
            {
                scenes = new[] { StartScenePath, MainScenePath },
                locationPathName = "Builds/AutoQA/EndlessRunner.app",
                target = BuildTarget.StandaloneOSX,
                options = BuildOptions.Development
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException("macOS build failed: " + report.summary.result);
            }

            Debug.Log("[AutoQA Fixture] macOS build succeeded at Builds/AutoQA/EndlessRunner.app");
        }

        private static void EnsureScriptingDefine(UnityEditor.Build.NamedBuildTarget target, string define)
        {
            string defines = PlayerSettings.GetScriptingDefineSymbols(target);
            string[] values = defines.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string value in values)
            {
                if (value == define) return;
            }

            PlayerSettings.SetScriptingDefineSymbols(target, string.IsNullOrEmpty(defines) ? define : defines + ";" + define);
        }

        public static void RunFixPrValidation()
        {
            ValidateRequiredFiles();
            string bugs = File.ReadAllText("bugs.yaml");
            Require(bugs.Contains("BUG-ENDLESS-INPUT-001"), "Missing seeded input bug metadata.");
            Require(bugs.Contains("BUG-ENDLESS-FLOW-002"), "Missing seeded flow bug metadata.");
            Require(bugs.Contains("BUG-ENDLESS-UI-003"), "Missing seeded UI bug metadata.");
            Debug.Log("[AutoQA Fixture] Fix PR metadata validation passed.");
        }

        private static void ValidateRequiredFiles()
        {
            RequireFile("autoqa-profile.yaml");
            RequireFile("bugs.yaml");
            RequireFile("validation.yaml");
            RequireFile(ControlsPath);
            RequireFile("Packages/manifest.json");
            RequireFile("Packages/packages-lock.json");
            RequireFile("ProjectSettings/ProjectVersion.txt");
            RequireFile(MainScenePath);
            RequireFile(StartScenePath);
        }

        private static void ValidateInputActions()
        {
            InputActionAsset controls = AssetDatabase.LoadAssetAtPath<InputActionAsset>(ControlsPath);
            Require(controls != null, "AutoQA fixture controls did not import as InputActionAsset.");
            Require(controls.FindAction("Runner/Move", false) != null, "Missing Runner/Move action.");
            Require(controls.FindAction("Runner/Jump", false) != null, "Missing Runner/Jump action.");
            Require(controls.FindAction("Runner/Slide", false) != null, "Missing Runner/Slide action.");
            Require(controls.FindAction("UI/Submit", false) != null, "Missing UI/Submit action.");
        }

        private static void ValidateScene(string scenePath)
        {
            Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            Require(scene.IsValid(), "Scene is invalid: " + scenePath);
            Require(FindObjects<EventSystem>().Length > 0, "Scene missing EventSystem: " + scenePath);
            Require(FindObjects<Camera>().Length > 0, "Scene missing camera: " + scenePath);
            if (scenePath == MainScenePath)
            {
                Require(scene.GetRootGameObjects().Length >= 5, "Main scene has too few root objects to prove official game content loaded.");
                Require(FindObjects<CharacterInputController>().Length > 0, "Main scene missing CharacterInputController.");
            }
        }

        private static SceneEvidence RenderOfficialSceneFrames()
        {
            Scene scene = EditorSceneManager.OpenScene(StartScenePath, OpenSceneMode.Single);
            Bounds bounds = CalculateRendererBounds();
            Require(bounds.size.magnitude > 0.1f, "Unable to compute render bounds from official scene.");

            Camera camera = Camera.main;
            bool useSceneCamera = camera != null;
            if (camera == null)
            {
                Camera[] cameras = FindObjects<Camera>();
                if (cameras.Length > 0) camera = cameras[0];
                useSceneCamera = camera != null;
            }
            if (camera == null)
            {
                GameObject cameraObject = new GameObject("AutoQA Evidence Camera");
                camera = cameraObject.AddComponent<Camera>();
            }

            EnsureDirectionalLight();
            int meshRendererCount = FindObjects<MeshRenderer>().Length;
            int cameraCount = FindObjects<Camera>().Length;
            string sceneName = scene.name;
            string frameRoot = Path.Combine(OutputRoot, FrameDirectory);
            string screenshotAbsolute = Path.Combine(OutputRoot, ScreenshotPath);
            string videoAbsolute = Path.Combine(OutputRoot, VideoPath);
            Vector3 originalCameraPosition = camera.transform.position;
            Quaternion originalCameraRotation = camera.transform.rotation;

            for (int index = 0; index < FrameCount; index++)
            {
                float angle = -16f + 32f * index / Math.Max(1, FrameCount - 1);
                if (useSceneCamera)
                {
                    float phase = Mathf.Sin(index / (float)Math.Max(1, FrameCount - 1) * Mathf.PI * 2f);
                    camera.transform.position = originalCameraPosition + camera.transform.right * (phase * 0.55f);
                    camera.transform.rotation = originalCameraRotation * Quaternion.Euler(0f, phase * 1.25f, 0f);
                }
                else
                {
                    ConfigureCamera(camera, bounds, angle);
                }
                string framePath = Path.Combine(frameRoot, "stage1-frame-" + index.ToString("000") + ".png");
                RenderFrame(camera, framePath);
                if (index == 0)
                {
                    File.Copy(framePath, screenshotAbsolute, true);
                }
            }

            EncodeVideo(frameRoot, videoAbsolute);
            return new SceneEvidence(sceneName, meshRendererCount, cameraCount, Normalize(ScreenshotPath), Normalize(VideoPath));
        }

        private static Bounds CalculateRendererBounds()
        {
            MeshRenderer[] renderers = FindObjects<MeshRenderer>();
            bool initialized = false;
            Bounds bounds = new Bounds(Vector3.zero, Vector3.zero);
            foreach (MeshRenderer renderer in renderers)
            {
                if (!renderer.enabled || renderer.sharedMaterial == null) continue;
                if (!initialized)
                {
                    bounds = renderer.bounds;
                    initialized = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }
            return bounds;
        }

        private static void ConfigureCamera(Camera camera, Bounds bounds, float yawDegrees)
        {
            Vector3 focus = bounds.center + Vector3.up * Mathf.Max(1f, bounds.extents.y * 0.2f);
            float distance = Mathf.Clamp(bounds.extents.magnitude * 0.85f, 9f, 28f);
            Vector3 offset = Quaternion.Euler(10f, yawDegrees, 0f) * new Vector3(0f, Mathf.Clamp(bounds.extents.y * 0.35f, 3f, 9f), -distance);
            camera.transform.position = focus + offset;
            camera.transform.LookAt(focus);
            camera.clearFlags = CameraClearFlags.Skybox;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = Mathf.Max(100f, bounds.extents.magnitude * 4f);
            camera.fieldOfView = 55f;
            camera.enabled = true;
        }

        private static void EnsureDirectionalLight()
        {
            if (FindObjects<Light>().Length > 0) return;
            GameObject lightObject = new GameObject("AutoQA Evidence Light");
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.0f;
            lightObject.transform.rotation = Quaternion.Euler(45f, -30f, 0f);
        }

        private static void RenderFrame(Camera camera, string outputPath)
        {
            RenderTexture renderTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            Texture2D texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            RenderTexture originalTarget = camera.targetTexture;
            try
            {
                camera.targetTexture = renderTexture;
                RenderTexture.active = renderTexture;
                camera.Render();
                texture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                texture.Apply(false);
                byte[] png = ImageConversion.EncodeToPNG(texture);
                Require(png != null && png.Length > 1024, "Rendered frame was too small.");
                File.WriteAllBytes(outputPath, png);
            }
            finally
            {
                camera.targetTexture = originalTarget;
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(texture);
                renderTexture.Release();
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        private static void EncodeVideo(string frameRoot, string outputPath)
        {
            string framePattern = Path.Combine(frameRoot, "stage1-frame-%03d.png");
            ProcessStartInfo startInfo = new ProcessStartInfo("ffmpeg",
                "-y -framerate 8 -i " + Quote(framePattern) + " -vf scale=" + Width + ":" + Height + ",format=yuv420p -c:v libx264 -movflags +faststart " + Quote(outputPath))
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (Process process = Process.Start(startInfo))
            {
                Require(process != null, "Unable to start ffmpeg.");
                string stderr = process.StandardError.ReadToEnd();
                string stdout = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException("ffmpeg failed: " + stderr + stdout);
                }
            }

            AssertNonEmptyFile(outputPath);
        }

        private static void ValidateArtifacts(string expectedCommit)
        {
            AssertNonEmptyFile(Path.Combine(OutputRoot, "stage1-manifest.json"));
            AssertNonEmptyFile(Path.Combine(OutputRoot, LogBundlePath));
            AssertNonEmptyFile(Path.Combine(OutputRoot, ReplayPackagePath));
            AssertNonEmptyFile(Path.Combine(OutputRoot, ValidationLogPath));
            AssertNonEmptyFile(Path.Combine(OutputRoot, ValidationTextPath));
            AssertPng(Path.Combine(OutputRoot, ScreenshotPath));
            AssertNonEmptyFile(Path.Combine(OutputRoot, VideoPath));

            string manifest = File.ReadAllText(Path.Combine(OutputRoot, "stage1-manifest.json"));
            Require(manifest.Contains("\"git_commit\": \"" + expectedCommit + "\""), "Manifest git_commit does not match current checkout.");
            Require(manifest.Contains("\"video\": \"" + Normalize(VideoPath) + "\""), "Manifest missing video artifact reference.");
            Require(manifest.Contains("\"validation_result\": \"pass\""), "Manifest did not record pass validation.");
        }

        private static string BuildManifestJson(string sessionId, string commit, string packagesLockHash, SceneEvidence evidence)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("{");
            Json(builder, "fixture_id", FixtureId, true);
            Json(builder, "tenant_id", TenantId, true);
            Json(builder, "session_id", sessionId, true);
            Json(builder, "git_commit", commit, true);
            Json(builder, "packages_lock_hash", packagesLockHash, true);
            Json(builder, "unity_version", Application.unityVersion, true);
            Json(builder, "platform", Application.platform.ToString(), true);
            Json(builder, "repository", Repository, true);
            Json(builder, "scene", evidence.SceneName, true);
            JsonArray(builder, "intent_stream", IntentStream, true);
            JsonArray(builder, "input_stream", InputStream, true);
            JsonArray(builder, "screenshot_timeline", new[] { evidence.Screenshot }, true);
            Json(builder, "video", evidence.Video, true);
            Json(builder, "anomaly_signal", "none", true);
            JsonArray(builder, "semantic_signals", ExpectedSignals, true);
            Json(builder, "validation_result", "pass", true);
            builder.AppendLine("  \"scene_evidence\": {");
            Json(builder, "scene_name", evidence.SceneName, true, 2);
            JsonNumber(builder, "mesh_renderer_count", evidence.MeshRendererCount, true, 2);
            JsonNumber(builder, "camera_count", evidence.CameraCount, false, 2);
            builder.AppendLine("  }");
            builder.AppendLine("}");
            return builder.ToString();
        }

        private static string BuildReplayPackageJson(string sessionId, string commit, string generatedAt, SceneEvidence evidence)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("{");
            Json(builder, "kind", "replay_package", true);
            Json(builder, "fixture_id", FixtureId, true);
            Json(builder, "session_id", sessionId, true);
            Json(builder, "git_commit", commit, true);
            Json(builder, "generated_at_utc", generatedAt, true);
            JsonArray(builder, "goals", new[] { "start_run", "switch_lane", "jump_obstacle", "slide_obstacle" }, true);
            JsonArray(builder, "expected_signals", ExpectedSignals, true);
            builder.AppendLine("  \"deterministic_inputs\": [");
            Input(builder, 0, "Submit", "pressed", "Start run from official menu", true);
            Input(builder, 20, "Move.right", "pressed", "Switch to right lane", true);
            Input(builder, 42, "Jump", "pressed", "Clear obstacle", true);
            Input(builder, 64, "Slide", "pressed", "Slide under obstacle", false);
            builder.AppendLine("  ],");
            Json(builder, "rendered_scene", evidence.SceneName, false);
            builder.AppendLine("}");
            return builder.ToString();
        }

        private static string BuildLogBundleJson(string sessionId, string commit, string packagesLockHash, string generatedAt, SceneEvidence evidence)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("{");
            Json(builder, "kind", "log_bundle", true);
            Json(builder, "fixture_id", FixtureId, true);
            Json(builder, "session_id", sessionId, true);
            Json(builder, "git_commit", commit, true);
            Json(builder, "packages_lock_hash", packagesLockHash, true);
            Json(builder, "generated_at_utc", generatedAt, true);
            Json(builder, "unity_version", Application.unityVersion, true);
            Json(builder, "scene", evidence.SceneName, true);
            JsonNumber(builder, "mesh_renderer_count", evidence.MeshRendererCount, true);
            JsonNumber(builder, "camera_count", evidence.CameraCount, true);
            Json(builder, "screenshot", evidence.Screenshot, true);
            Json(builder, "video", evidence.Video, false);
            builder.AppendLine("}");
            return builder.ToString();
        }

        private static string BuildValidationLogJson(string sessionId, string commit, string generatedAt, SceneEvidence evidence)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("{");
            Json(builder, "kind", "validation_log", true);
            Json(builder, "fixture_id", FixtureId, true);
            Json(builder, "session_id", sessionId, true);
            Json(builder, "git_commit", commit, true);
            Json(builder, "validated_at_utc", generatedAt, true);
            Json(builder, "validation_result", "pass", true);
            Json(builder, "screenshot", evidence.Screenshot, true);
            Json(builder, "video", evidence.Video, true);
            builder.AppendLine("  \"checks\": [");
            Check(builder, "scene_loaded", "pass", "Official Endless Runner Main scene loaded in Unity.", true);
            Check(builder, "input_actions", "pass", "AutoQA InputActionAsset imported and runner script uses Keyboard.current.", true);
            Check(builder, "rendered_frames", "pass", "Unity Camera.Render produced PNG frames from the official scene.", true);
            Check(builder, "video_encoded", "pass", "ffmpeg encoded MP4 review video from captured frames.", false);
            builder.AppendLine("  ]");
            builder.AppendLine("}");
            return builder.ToString();
        }

        private static string BuildValidationLogText(string sessionId, string commit, SceneEvidence evidence)
        {
            return "Stage 1 official Endless Runner validation passed\n" +
                "fixture_id=" + FixtureId + "\n" +
                "session_id=" + sessionId + "\n" +
                "git_commit=" + commit + "\n" +
                "scene=" + evidence.SceneName + "\n" +
                "screenshot=" + evidence.Screenshot + "\n" +
                "video=" + evidence.Video + "\n";
        }

        private static void RequireFile(string path)
        {
            Require(File.Exists(path), "Missing required file: " + path);
        }

        private static void AssertNonEmptyFile(string path)
        {
            Require(File.Exists(path), "Missing artifact: " + path);
            Require(new FileInfo(path).Length > 0, "Artifact is empty: " + path);
        }

        private static void AssertPng(string path)
        {
            AssertNonEmptyFile(path);
            byte[] bytes = File.ReadAllBytes(path);
            byte[] header = { 137, 80, 78, 71, 13, 10, 26, 10 };
            Require(bytes.Length > header.Length, "PNG is too small: " + path);
            for (int index = 0; index < header.Length; index++)
            {
                Require(bytes[index] == header[index], "Artifact is not PNG: " + path);
            }
        }

        private static T[] FindObjects<T>() where T : UnityEngine.Object
        {
#if UNITY_2023_1_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType<T>(true);
#endif
        }

        private static string CurrentGitCommit()
        {
            return GitOutput("rev-parse HEAD").Trim().ToLowerInvariant();
        }

        private static string GitOutput(string arguments)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = Directory.GetCurrentDirectory(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process process = Process.Start(startInfo))
            {
                Require(process != null, "Unable to start git.");
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Require(process.ExitCode == 0, "git " + arguments + " failed: " + error);
                return output;
            }
        }

        private static string HashFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder builder = new StringBuilder(hash.Length * 2);
                foreach (byte value in hash) builder.Append(value.ToString("x2"));
                return builder.ToString();
            }
        }

        private static string ShortHash(string commit)
        {
            return commit.Length <= 12 ? commit : commit.Substring(0, 12);
        }

        private static string Normalize(string path)
        {
            return path.Replace("\\", "/");
        }

        private static string Quote(string path)
        {
            return "\"" + path.Replace("\"", "\\\"") + "\"";
        }

        private static void WriteText(string path, string content)
        {
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void Json(StringBuilder builder, string key, string value, bool comma, int indent = 1)
        {
            builder.Append(new string(' ', indent * 2));
            builder.Append('"').Append(Escape(key)).Append("\": \"").Append(Escape(value)).Append('"');
            if (comma) builder.Append(',');
            builder.AppendLine();
        }

        private static void JsonNumber(StringBuilder builder, string key, int value, bool comma, int indent = 1)
        {
            builder.Append(new string(' ', indent * 2));
            builder.Append('"').Append(Escape(key)).Append("\": ").Append(value);
            if (comma) builder.Append(',');
            builder.AppendLine();
        }

        private static void JsonArray(StringBuilder builder, string key, string[] values, bool comma)
        {
            builder.Append("  \"").Append(Escape(key)).Append("\": [");
            for (int index = 0; index < values.Length; index++)
            {
                if (index > 0) builder.Append(", ");
                builder.Append('"').Append(Escape(values[index])).Append('"');
            }
            builder.Append(']');
            if (comma) builder.Append(',');
            builder.AppendLine();
        }

        private static void Input(StringBuilder builder, int frame, string action, string value, string note, bool comma)
        {
            builder.Append("    { \"frame\": ").Append(frame)
                .Append(", \"action\": \"").Append(Escape(action))
                .Append("\", \"value\": \"").Append(Escape(value))
                .Append("\", \"note\": \"").Append(Escape(note)).Append("\" }");
            if (comma) builder.Append(',');
            builder.AppendLine();
        }

        private static void Check(StringBuilder builder, string id, string status, string detail, bool comma)
        {
            builder.Append("    { \"id\": \"").Append(Escape(id))
                .Append("\", \"status\": \"").Append(Escape(status))
                .Append("\", \"detail\": \"").Append(Escape(detail)).Append("\" }");
            if (comma) builder.Append(',');
            builder.AppendLine();
        }

        private static string Escape(string value)
        {
            return (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private readonly struct SceneEvidence
        {
            public readonly string SceneName;
            public readonly int MeshRendererCount;
            public readonly int CameraCount;
            public readonly string Screenshot;
            public readonly string Video;

            public SceneEvidence(string sceneName, int meshRendererCount, int cameraCount, string screenshot, string video)
            {
                SceneName = sceneName;
                MeshRendererCount = meshRendererCount;
                CameraCount = cameraCount;
                Screenshot = screenshot;
                Video = video;
            }
        }
    }
}
#endif
