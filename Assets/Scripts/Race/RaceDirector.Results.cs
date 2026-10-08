using CarRace.Track;
using UnityEngine;

namespace CarRace.UnityGame
{
    /// <summary>
    /// The results card, once you have taken the flag or been shown the black one, in the
    /// timing panel's style: a header band, your finish large with your race in four figures,
    /// then the classification as rows, each car in its own paint, the podium in gold, silver
    /// and bronze, places won and lost as arrows and the fastest lap in purple. It slides in
    /// and the rows follow one after another. The order is RaceControl.Classification's:
    /// finishers by race time with penalties in it, then everyone still running by distance.
    /// </summary>
    public sealed partial class RaceDirector
    {
        static readonly Color CardPanel = new Color(0.05f, 0.06f, 0.1f, 0.94f);
        static readonly Color CardAccent = new Color(0.9f, 0.12f, 0.1f);
        static readonly Color CardAccentLight = new Color(1f, 0.55f, 0.1f);
        static readonly Color CardMuted = new Color(0.62f, 0.64f, 0.72f);
        static readonly Color CardBlock = new Color(0.12f, 0.13f, 0.18f, 0.95f);
        static readonly Color CardPurple = new Color(0.66f, 0.32f, 1f);
        static readonly Color CardUp = new Color(0.25f, 0.9f, 0.4f);
        static readonly Color CardDown = new Color(1f, 0.3f, 0.25f);
        static readonly Color CardYou = new Color(0.9f, 0.12f, 0.1f, 0.3f);
        static readonly Color[] Podium =
        {
            new Color(0.98f, 0.78f, 0.2f),   // gold
            new Color(0.78f, 0.8f, 0.85f),   // silver
            new Color(0.8f, 0.5f, 0.25f),    // bronze
        };

        const float CardWidthPx = 940f, HeaderPx = 54f, HeroPx = 150f, ColumnsPx = 30f, RowPx = 36f, FooterPx = 96f;
        float _resultsFrom = -1f;
        GUIStyle _cardTitle, _cardText, _cardBold, _cardSmall, _cardHuge, _cardButton;

        void Results()
        {
            if (Event.current.type == EventType.Layout) return;
            if (_resultsFrom < 0f) _resultsFrom = Time.unscaledTime;
            float t = Time.unscaledTime - _resultsFrom;
            CardStyles();

            RaceControl.Entry[] order = _control.Classification();
            RaceControl.Entry me = PlayerEntry;
            float winner = order[0].Finished ? order[0].ResultS : 0f;
            float fastest = float.MaxValue;
            foreach (RaceControl.Entry e in order) fastest = Mathf.Min(fastest, e.BestLapS);
            bool pits = TyreWearRate > 0f;

            // The race behind dims, and the card rises into place.
            float shown = Smooth(Mathf.Clamp01(t / 0.45f));
            if (Event.current.type == EventType.Repaint)
                Hud.Fill(new Rect(0f, 0f, Screen.width, Screen.height), new Color(0f, 0f, 0f, 0.55f * shown));
            float width = Hud.Px(CardWidthPx);
            float height = Hud.Px(HeaderPx + HeroPx + ColumnsPx + FooterPx) + order.Length * Hud.Px(RowPx);
            var card = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f + Hud.Px(40f) * (1f - shown), width, height);
            Color fade = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, shown);
            float pad = Hud.Px(24f);

            if (Event.current.type == EventType.Repaint)
            {
                Hud.Rounded(card, CardPanel);
                // Header band: rounded on top, square below, the lighter stripe under it.
                float header = Hud.Px(HeaderPx);
                Hud.Rounded(new Rect(card.x, card.y, width, header), CardAccent);
                Hud.Fill(new Rect(card.x, card.y + header * 0.5f, width, header * 0.5f), CardAccent);
                Hud.Fill(new Rect(card.x, card.y + header, width, Hud.Px(3f)), CardAccentLight);
                _cardTitle.alignment = TextAnchor.MiddleLeft;
                GUI.Label(new Rect(card.x + pad, card.y, width, header), "RACE RESULT", _cardTitle);
                _cardSmall.alignment = TextAnchor.MiddleRight;
                _cardSmall.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
                GUI.Label(new Rect(card.x, card.y, width - pad, header),
                          $"{track.trackName.ToUpperInvariant()}   ·   {raceLaps} {(raceLaps == 1 ? "LAP" : "LAPS")}", _cardSmall);

                Hero(me, order.Length, fastest, new Rect(card.x + pad, card.y + header + Hud.Px(18f), width - 2f * pad, Hud.Px(HeroPx - 30f)));
            }

            // The classification.
            float y = card.y + Hud.Px(HeaderPx + HeroPx);
            var columns = Columns(card.x + pad, width - 2f * pad, pits);
            if (Event.current.type == EventType.Repaint)
            {
                _cardSmall.normal.textColor = CardMuted;
                ColumnHead(columns.pos, y, "POS", TextAnchor.MiddleCenter);
                ColumnHead(columns.name, y, "DRIVER", TextAnchor.MiddleLeft);
                ColumnHead(columns.grid, y, "GRID", TextAnchor.MiddleCenter);
                ColumnHead(columns.best, y, "BEST LAP", TextAnchor.MiddleRight);
                ColumnHead(columns.time, y, "TIME / GAP", TextAnchor.MiddleRight);
                ColumnHead(columns.pen, y, "PEN", TextAnchor.MiddleRight);
                if (pits) ColumnHead(columns.pits, y, "PITS", TextAnchor.MiddleRight);
                if (!Lan) ColumnHead(columns.hits, y, "HITS", TextAnchor.MiddleRight);
                Hud.Fill(new Rect(card.x + pad, y + Hud.Px(ColumnsPx) - Hud.Px(2f), width - 2f * pad, Hud.Px(1f)), new Color(1f, 1f, 1f, 0.12f));
            }
            y += Hud.Px(ColumnsPx);
            for (int i = 0; i < order.Length; i++)
            {
                // Each row in turn, a moment after the one above.
                float rowShown = Smooth(Mathf.Clamp01((t - 0.35f - 0.07f * i) / 0.3f));
                if (Event.current.type == EventType.Repaint && rowShown > 0f)
                {
                    GUI.color = new Color(1f, 1f, 1f, shown * rowShown);
                    Row(order[i], i, new Rect(card.x + pad - Hud.Px(30f) * (1f - rowShown), y, width - 2f * pad, Hud.Px(RowPx)),
                        columns, winner, fastest, pits);
                }
                y += Hud.Px(RowPx);
            }
            GUI.color = new Color(1f, 1f, 1f, shown);

            // Footer: what the times include, and the way on.
            float footer = card.yMax - Hud.Px(FooterPx);
            if (Event.current.type == EventType.Repaint)
            {
                _cardSmall.alignment = TextAnchor.MiddleLeft;
                _cardSmall.normal.textColor = CardMuted;
                GUI.Label(new Rect(card.x + pad, footer + Hud.Px(8f), width, Hud.Px(20f)),
                          $"Times include penalties.{(fastest < float.MaxValue ? "  Purple: the fastest lap of the race." : "")}", _cardSmall);
            }
            GUI.color = fade;
            if (Time.timeScale <= 0f) return;   // the pause menu is over the card then
            Buttons(new Rect(card.x + pad, footer + Hud.Px(36f), width - 2f * pad, Hud.Px(46f)));
        }

        /// <summary>Your finish: the place, large, in its podium colour, what it was, and four
        /// figures from your race.</summary>
        void Hero(RaceControl.Entry me, int cars, float fastest, Rect area)
        {
            bool dsq = me.Disqualified;
            Color place = dsq ? CardDown : me.Position <= 3 ? Podium[me.Position - 1] : Color.white;
            _cardHuge.normal.textColor = place;
            _cardHuge.alignment = TextAnchor.MiddleLeft;
            var big = new Rect(area.x, area.y - Hud.Px(10f), Hud.Px(190f), area.height);
            GUI.Label(big, dsq ? "DSQ" : $"P{me.Position}", _cardHuge);
            _cardSmall.alignment = TextAnchor.UpperLeft;
            _cardSmall.normal.textColor = CardMuted;
            if (!dsq) GUI.Label(new Rect(area.x + Hud.Px(4f), area.yMax - Hud.Px(24f), Hud.Px(190f), Hud.Px(20f)), $"OF {cars}", _cardSmall);

            string verdict = dsq ? "DISQUALIFIED" : me.Position == 1 ? "VICTORY" : me.Position <= 3 ? "PODIUM" : "FINISHED";
            _cardBold.alignment = TextAnchor.UpperLeft;
            _cardBold.normal.textColor = place;
            float x = area.x + Hud.Px(200f);
            GUI.Label(new Rect(x, area.y, area.width, Hud.Px(30f)), verdict, _cardBold);

            int gained = me.Grid - me.Position;
            string moved = dsq ? "=" : gained > 0 ? $"▲ {gained}" : gained < 0 ? $"▼ {-gained}" : "=";
            Color movedColour = dsq || gained == 0 ? Color.white : gained > 0 ? CardUp : CardDown;
            var tiles = new (string label, string value, Color colour)[]
            {
                ("RACE TIME", dsq ? "DSQ" : me.Finished ? Format(me.ResultS) : "-", Color.white),
                ("BEST LAP", me.BestLapS < float.MaxValue ? Format(me.BestLapS) : "-", me.BestLapS == fastest ? CardPurple : Color.white),
                ($"FROM P{me.Grid}", moved, movedColour),
                ("PENALTIES", me.PenaltyS > 0f ? $"+{me.PenaltyS:0} s" : "NONE", me.PenaltyS > 0f ? CardDown : Color.white),
            };
            float gap = Hud.Px(10f), tileWidth = (area.xMax - x - 3f * gap) / 4f, top = area.y + Hud.Px(40f), tileHeight = Hud.Px(64f);
            for (int k = 0; k < tiles.Length; k++)
            {
                var tile = new Rect(x + k * (tileWidth + gap), top, tileWidth, tileHeight);
                Hud.Rounded(tile, CardBlock);
                _cardSmall.alignment = TextAnchor.UpperCenter;
                _cardSmall.normal.textColor = CardMuted;
                GUI.Label(new Rect(tile.x, tile.y + Hud.Px(8f), tile.width, Hud.Px(18f)), tiles[k].label, _cardSmall);
                _cardBold.alignment = TextAnchor.UpperCenter;
                _cardBold.normal.textColor = tiles[k].colour;
                GUI.Label(new Rect(tile.x, tile.y + Hud.Px(28f), tile.width, Hud.Px(30f)), tiles[k].value, _cardBold);
            }
        }

        struct CardColumns { public Rect pos, swatch, name, grid, best, time, pen, pits, hits; }

        CardColumns Columns(float x, float width, bool pits)
        {
            float h = Hud.Px(ColumnsPx);
            Rect At(float from, float w) => new Rect(x + Hud.Px(from), 0f, Hud.Px(w), h);
            // From the right: hits, pits, pen, time, best; the name takes what is left.
            float right = width / Hud.Scale;
            var c = new CardColumns();
            if (!Lan) { c.hits = At(right - 56f, 56f); right -= 64f; }
            if (pits) { c.pits = At(right - 50f, 50f); right -= 58f; }
            c.pen = At(right - 60f, 60f); right -= 72f;
            c.time = At(right - 120f, 120f); right -= 136f;
            c.best = At(right - 110f, 110f); right -= 126f;
            c.grid = At(right - 64f, 64f); right -= 72f;
            c.pos = At(0f, 40f);
            c.swatch = At(46f, 5f);
            c.name = At(62f, right - 62f);
            return c;
        }

        void ColumnHead(Rect column, float y, string text, TextAnchor anchor)
        {
            _cardSmall.alignment = anchor;
            GUI.Label(new Rect(column.x, y, column.width, Hud.Px(ColumnsPx)), text, _cardSmall);
        }

        void Row(RaceControl.Entry e, int index, Rect row, CardColumns c, float winner, float fastest, bool pits)
        {
            int entry = System.Array.IndexOf(_control.Entries, e);
            bool you = entry == _playerEntry, left = HasLeft(entry);
            float shift = row.x - c.pos.x;
            Rect In(Rect column) => new Rect(column.x + shift, row.y, column.width, row.height);

            if (you) Hud.Rounded(new Rect(row.x - Hud.Px(8f), row.y + Hud.Px(2f), row.width + Hud.Px(16f), row.height - Hud.Px(4f)), CardYou);
            else if (index % 2 == 1) Hud.Fill(new Rect(row.x - Hud.Px(8f), row.y + Hud.Px(2f), row.width + Hud.Px(16f), row.height - Hud.Px(4f)), new Color(1f, 1f, 1f, 0.03f));

            // The place in a badge, gold, silver and bronze for the podium.
            Rect pos = In(c.pos);
            var badge = new Rect(pos.center.x - Hud.Px(15f), pos.center.y - Hud.Px(13f), Hud.Px(30f), Hud.Px(26f));
            bool podium = !e.Disqualified && e.Position <= 3;
            Hud.Rounded(badge, podium ? Podium[e.Position - 1] : CardBlock);
            _cardText.alignment = TextAnchor.MiddleCenter;
            _cardText.fontStyle = FontStyle.Bold;
            _cardText.normal.textColor = podium ? new Color(0.08f, 0.08f, 0.1f) : e.Disqualified ? CardDown : Color.white;
            GUI.Label(badge, e.Disqualified ? "DQ" : e.Position.ToString(), _cardText);

            // The car's own paint, then the name.
            Rect swatch = In(c.swatch);
            Hud.Fill(new Rect(swatch.x, swatch.center.y - Hud.Px(11f), swatch.width, Hud.Px(22f)), EntryPaint(entry));
            _cardText.alignment = TextAnchor.MiddleLeft;
            _cardText.normal.textColor = Color.white;
            GUI.Label(In(c.name), e.Name.ToUpperInvariant(), _cardText);
            _cardText.fontStyle = FontStyle.Normal;

            // Places won or lost from the grid.
            int gained = e.Grid - e.Position;
            _cardText.alignment = TextAnchor.MiddleCenter;
            _cardText.normal.textColor = e.Disqualified || gained == 0 ? CardMuted : gained > 0 ? CardUp : CardDown;
            GUI.Label(In(c.grid), e.Disqualified || gained == 0 ? "=" : gained > 0 ? $"▲{gained}" : $"▼{-gained}", _cardText);

            _cardText.alignment = TextAnchor.MiddleRight;
            bool best = e.BestLapS < float.MaxValue && e.BestLapS == fastest;
            _cardText.normal.textColor = best ? CardPurple : Color.white;
            GUI.Label(In(c.best), e.BestLapS < float.MaxValue ? Format(e.BestLapS) : "-", _cardText);

            string time = e.Disqualified ? "DSQ" : !e.Finished ? (left ? "LEFT" : $"LAP {Mathf.Clamp(e.LapsComplete + 1, 1, raceLaps)}")
                        : e.Position == 1 ? Format(e.ResultS) : $"+{e.ResultS - winner:0.000}";
            _cardText.normal.textColor = e.Finished && e.Position == 1 ? Color.white : CardMuted;
            if (e.Disqualified) _cardText.normal.textColor = CardDown;
            GUI.Label(In(c.time), time, _cardText);

            _cardText.normal.textColor = e.PenaltyS > 0f ? CardDown : CardMuted;
            GUI.Label(In(c.pen), e.PenaltyS > 0f ? $"+{e.PenaltyS:0}s" : "-", _cardText);
            _cardText.normal.textColor = CardMuted;
            if (pits) GUI.Label(In(c.pits), e.PitStops.ToString(), _cardText);
            if (!Lan) GUI.Label(In(c.hits), e.Contacts.ToString(), _cardText);
        }

        /// <summary>The paint of the car behind an entry: by grid slot in a LAN race, else the
        /// AI in entry order and you last.</summary>
        Color EntryPaint(int entry)
        {
            CarController car = Lan ? (_grid != null && entry >= 0 && entry < _grid.Length ? _grid[entry] : null)
                              : entry == _playerEntry ? player : entry >= 0 && entry < aiCars.Length ? aiCars[entry] : null;
            return car != null ? PlayerSetup.BodyColour(car.transform.Find("Body")) : CardMuted;
        }

        void Buttons(Rect area)
        {
            float half = (area.width - Hud.Px(12f)) * 0.5f;
            var again = new Rect(area.x, area.y, half, area.height);
            var menu = new Rect(area.x + half + Hud.Px(12f), area.y, half, area.height);
            _hover.Begin();
            // In a LAN race the host takes everyone back to the lobby together to pick the next
            // race; the others wait for that. Main menu leaves the group.
            bool lanHost = Lan && LanSession.Active && LanSession.Current.Host != null;
            if (!Lan || lanHost)
            {
                if (CardButton(again, lanHost ? "RACE AGAIN, TOGETHER   ENTER" : "RACE AGAIN   ENTER", true))
                {
                    GameAudio.Confirm();
                    if (lanHost) LanSession.Current.ReturnToLobby(); else SettingsMenu.RestartRace();
                }
            }
            else
            {
                _cardSmall.alignment = TextAnchor.MiddleCenter;
                _cardSmall.normal.textColor = CardMuted;
                GUI.Label(again, "The host picks the next race", _cardSmall);
            }
            if (SettingsMenu.InRace && CardButton(menu, Lan ? "MAIN MENU (LEAVE THE GROUP)" : "MAIN MENU", false))
            {
                GameAudio.Back();
                SettingsMenu.MainMenu();
            }
        }

        /// <summary>A rounded button, as the lobby's: the accent for the way on, glass for back.</summary>
        bool CardButton(Rect rect, string label, bool primary)
        {
            bool over = rect.Contains(Event.current.mousePosition);
            if (Event.current.type == EventType.Repaint)
            {
                Color colour = primary ? (over ? CardAccentLight : CardAccent) : new Color(1f, 1f, 1f, over ? 0.22f : 0.1f);
                Hud.Rounded(rect, colour);
                GUI.Label(rect, label, _cardButton);
            }
            _hover.Watch(rect);
            return GUI.Button(rect, GUIContent.none, GUIStyle.none);
        }

        void CardStyles()
        {
            _cardTitle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.BoldAndItalic, normal = { textColor = Color.white } };
            _cardText ??= new GUIStyle(GUI.skin.label) { normal = { textColor = Color.white } };
            _cardBold ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            _cardSmall ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, normal = { textColor = CardMuted } };
            _cardHuge ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.BoldAndItalic, normal = { textColor = Color.white } };
            _cardButton ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.BoldAndItalic, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            _cardTitle.fontSize = Hud.Font(26);
            _cardText.fontSize = Hud.Font(18);
            _cardBold.fontSize = Hud.Font(24);
            _cardSmall.fontSize = Hud.Font(13);
            _cardHuge.fontSize = Hud.Font(92);
            _cardButton.fontSize = Hud.Font(19);
        }

        static float Smooth(float x) => x * x * (3f - 2f * x);
    }
}
