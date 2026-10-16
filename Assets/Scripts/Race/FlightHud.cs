using UnityEngine;
using UnityEngine.SceneManagement;

namespace CarRace.UnityGame
{
    /// <summary>
    /// The flying car's readouts, left of the dials (PLAN_IMAGINARY_CIRCUIT.md): the air left in
    /// the tank, the height over the road below with the flight ceiling marked on it, and whether
    /// the fan and the flight assist are on. Attached at every scene load to the player's car when
    /// it has thrusters, as Dashboard is to every player's car.
    /// </summary>
    public sealed class FlightHud : MonoBehaviour
    {
        const float DialPx = 210f, MarginPx = 12f, BottomPx = 40f;   // Dashboard's, at 1080p
        const float PanelWidthPx = 150f, PanelHeightPx = 236f, BarWidthPx = 34f, BarHeightPx = 112f;
        const float HeightScale = 1.2f;   // the height bar reaches this share past the ceiling

        CarController _car;
        DriverInput _driver;
        GUIStyle _label, _value;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialise()
        {
            SceneManager.sceneLoaded += (_, __) => Attach();
            Attach();
        }

        static void Attach()
        {
            foreach (var car in FindObjectsByType<CarController>(FindObjectsSortMode.None))
            {
                var driver = car.GetComponent<DriverInput>();
                if (driver == null || car.Sim == null || !car.Sim.Config.HasThrusters || car.GetComponent<FlightHud>() != null) continue;
                var hud = car.gameObject.AddComponent<FlightHud>();
                hud._car = car;
                hud._driver = driver;
            }
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            if (Hud.Hidden || _car == null || _car.Sim == null) return;
            _label ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.8f, 0.8f, 0.8f) } };
            _value ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            _label.fontSize = Hud.Font(13);
            _value.fontSize = Hud.Font(16);

            var sim = _car.Sim;
            float dial = Hud.Px(DialPx), margin = Hud.Px(MarginPx);
            float width = Hud.Px(PanelWidthPx), height = Hud.Px(PanelHeightPx);
            float dialTop = Screen.height - Hud.Px(BottomPx) - dial;
            var panel = new Rect(Screen.width - 3f * margin - 2f * dial - width, dialTop + (dial - height) * 0.5f, width, height);
            Hud.Rounded(panel, new Color(0.05f, 0.06f, 0.1f, 0.75f));

            float barWidth = Hud.Px(BarWidthPx), barHeight = Hud.Px(BarHeightPx), top = panel.y + Hud.Px(26f);
            var airBar = new Rect(panel.x + Hud.Px(24f), top, barWidth, barHeight);
            var heightBar = new Rect(panel.xMax - Hud.Px(24f) - barWidth, top, barWidth, barHeight);

            // Air: green, amber under 40%, red under 15%.
            float air = sim.AirShare;
            Color airColour = air < 0.15f ? new Color(0.9f, 0.15f, 0.1f) : air < 0.4f ? new Color(1f, 0.6f, 0.1f) : new Color(0.25f, 0.75f, 1f);
            Bar(airBar, air, airColour, "AIR", $"{air * 100f:0}%");

            // Height over the surface below, the ceiling a white line; nothing below in reach, "--".
            float ceiling = sim.Config.CeilingM;
            float above = sim.HeightAboveSurface;
            bool known = !float.IsInfinity(above);
            Bar(heightBar, known ? Mathf.Max(above, 0f) / (ceiling * HeightScale) : 0f, new Color(0.85f, 0.85f, 0.9f),
                "HEIGHT", known ? $"{Mathf.Max(above, 0f):0} m" : "--");
            float line = heightBar.yMax - heightBar.height / HeightScale;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(heightBar.x - Hud.Px(4f), line - 1f, heightBar.width + Hud.Px(8f), 2f), Texture2D.whiteTexture);

            // The fan and the assist, a line each.
            float y = panel.yMax - Hud.Px(54f);
            bool fan = _driver != null && _driver.FanOn;
            State(new Rect(panel.x, y, panel.width, Hud.Px(24f)), "FAN", fan);
            State(new Rect(panel.x, y + Hud.Px(24f), panel.width, Hud.Px(24f)), "ASSIST", _car.FlightAssist);
            GUI.color = Color.white;
        }

        void Bar(Rect bar, float share, Color colour, string name, string value)
        {
            GUI.Label(new Rect(bar.x - Hud.Px(10f), bar.y - Hud.Px(22f), bar.width + Hud.Px(20f), Hud.Px(18f)), name, _label);
            Hud.Rounded(bar, new Color(0.15f, 0.15f, 0.18f));
            float filled = bar.height * Mathf.Clamp01(share);
            if (filled > 0.5f) Hud.Rounded(new Rect(bar.x, bar.yMax - filled, bar.width, filled), colour);
            _value.normal.textColor = Color.white;
            GUI.Label(new Rect(bar.x - Hud.Px(16f), bar.yMax + Hud.Px(4f), bar.width + Hud.Px(32f), Hud.Px(22f)), value, _value);
        }

        void State(Rect area, string name, bool on)
        {
            _value.normal.textColor = on ? new Color(0.3f, 0.85f, 0.4f) : new Color(0.9f, 0.3f, 0.25f);
            GUI.Label(area, $"{name} {(on ? "ON" : "OFF")}", _value);
        }
    }
}
