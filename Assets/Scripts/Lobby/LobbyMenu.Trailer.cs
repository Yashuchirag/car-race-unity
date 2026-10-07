using UnityEngine;

namespace CarRace.UnityGame
{
    /// <summary>
    /// What the trailer (Trailer) does to the lobby, as a person would with the mouse: change
    /// tab, pick a body, a colour or a circuit, open the setup on a tab, hide the menu.
    /// </summary>
    public sealed partial class LobbyMenu
    {
        public LobbyCamera Orbit => _orbit;
        bool _bare;   // hidden without the SHOW MENU button

        public void TrailerTab(int tab)
        {
            _tab = (Tab)Mathf.Clamp(tab, 0, TabNames.Length - 1);
            _tabChangedAt = Time.unscaledTime;
        }

        public void TrailerHideMenu(bool hidden) => _menuHidden = _bare = hidden;

        public void TrailerBody(int design)
        {
            PlayerSetup.DesignIndex = design;
            CarDesigns.Apply(displayCar, design);
            _statsFor = null;
        }

        public void TrailerColour(int colour)
        {
            PlayerSetup.ColourIndex = colour;
            Color.RGBToHSV(PlayerSetup.Colour, out _hue, out _saturation, out _brightness);
            Repaint();
        }

        public int CircuitCount => _circuits.Count;

        public void TrailerCircuit(int index) => ChosenScene = _circuits[Mathf.Clamp(index, 0, _circuits.Count - 1)].scene;

        public void TrailerSetup(int tab)
        {
            if (!_setupOpen && car != null) OpenSetup();
            _setupTab = Mathf.Clamp(tab, 0, SetupTabs.Length - 1);
        }
    }
}
