using UnityEditor;
using UnityEngine;

namespace Emas.Editor
{
    /// <summary>Provides pose comparison tools and passive tracking diagnostics for every live Realm.</summary>
    public sealed class DiagnosticsWindow : EditorWindow
    {
        private const float MinimumWindowWidth = 360f;
        private const float MinimumWindowHeight = 300f;
        private const float HeaderBottomSpacing = 6f;

        private DiagnosticsPanel _panel;

        /// <summary>Opens diagnostics without creating a Realm or starting tracking.</summary>
        [MenuItem("Window/Emas")]
        public static void ShowWindow()
        {
            DiagnosticsWindow window = GetWindow<DiagnosticsWindow>("Emas");
            window.minSize = new Vector2(MinimumWindowWidth, MinimumWindowHeight);
        }

        private void OnInspectorUpdate()
        {
            Repaint();
        }

        private void OnGUI()
        {
            // Keep selection and scroll positions between repaints. Tracking updates happen elsewhere.
            if (_panel == null)
            {
                _panel = new DiagnosticsPanel();
            }
            using (new EditorGUILayout.VerticalScope())
            {
                InspectorLayout.Header("Emas", "Pose comparison and live tracking. Package version " + Package.Version);
                EditorGUILayout.Space(HeaderBottomSpacing);
                _panel.Draw(false);
            }
        }
    }
}
