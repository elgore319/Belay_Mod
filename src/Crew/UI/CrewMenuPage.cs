using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Crew.UI
{
    // The full-screen mod page
    public partial class CrewMenu
    {
        internal static System.Action<Rect> OutfitPreviewDrawer;

        private const float RefHeight = 1080f;
        private const float Margin = 80f;
        private const float NavWidth = 280f;
        private const float HeaderHeight = 120f;

        private static readonly Tab[] PageTabs = { Tab.Lobby, Tab.Players, Tab.Rules, Tab.Mods, Tab.Settings };

        private bool pageMode;
        // The page opened from the game's Cosmetics screen: just the outfit and BACK
        private bool outfitPage;
        private bool pageInRun;
        private Vector2 pageScroll;
        private readonly List<Canvas> hiddenCanvases = new List<Canvas>();
        private GUIStyle pageTitle;
        private GUIStyle pageSubtitle;
        private GUIStyle navButton;
        private GUIStyle navSelected;
        private GUIStyle bigButton;
        private GUIStyle campaignButton;
        private GUISkin stylesFor;

        private void ShowPage()
        {
            hiddenCanvases.Clear();
            if (CL_GameManager.IsInGame())
            {
                GameObject pause = CL_GameManager.gMan != null ? CL_GameManager.gMan.pauseMenu : null;
                if (pause != null)
                {
                    foreach (Canvas canvas in pause.GetComponentsInParent<Canvas>(true).Concat(pause.GetComponentsInChildren<Canvas>(true)))
                    {
                        if (canvas.isRootCanvas && canvas.enabled)
                        {
                            canvas.enabled = false;
                            hiddenCanvases.Add(canvas);
                        }
                    }
                }
                return;
            }
            MenuManager manager = FindFirstObjectByType<MenuManager>();
            if (manager == null)
            {
                return;
            }
            foreach (Canvas canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.InstanceID))
            {
                if (canvas.isRootCanvas && canvas.enabled && canvas.gameObject.scene == manager.gameObject.scene)
                {
                    canvas.enabled = false;
                    hiddenCanvases.Add(canvas);
                }
            }
        }

        private void HidePage()
        {
            foreach (Canvas canvas in hiddenCanvases)
            {
                if (canvas != null)
                {
                    canvas.enabled = true;
                }
            }
            hiddenCanvases.Clear();
        }

        private void BuildPageStyles()
        {
            if (stylesFor == GUI.skin && pageTitle != null)
            {
                return;
            }
            stylesFor = GUI.skin;
            pageTitle = new GUIStyle(GUI.skin.label) { fontSize = 64, alignment = TextAnchor.LowerLeft, wordWrap = false };
            pageTitle.normal.textColor = CrewTheme.Text;
            pageSubtitle = new GUIStyle(GUI.skin.label) { fontSize = 24, alignment = TextAnchor.LowerLeft, wordWrap = false };
            pageSubtitle.normal.textColor = CrewTheme.Dim;

            GUIStyle baseTab = CrewTheme.Tab ?? GUI.skin.button;
            navButton = new GUIStyle(GUI.skin.button) { fontSize = 26, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(22, 12, 6, 6) };
            navSelected = new GUIStyle(navButton);
            navSelected.normal = baseTab.onNormal;
            navSelected.hover = baseTab.onHover;
            navSelected.active = baseTab.onActive;

            bigButton = new GUIStyle(GUI.skin.button) { fontSize = 26, alignment = TextAnchor.MiddleCenter };
            campaignButton = new GUIStyle(bigButton) { fontSize = 30 };
            campaignButton.normal.textColor = CrewTheme.Red;
            campaignButton.hover.textColor = CrewTheme.Text;
        }

        private void DrawPage()
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                SetOpen(false);
                return;
            }
            BuildPageStyles();
            float scale = Screen.height / RefHeight;
            float width = Screen.width / scale;
            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            try
            {
                Fill(new Rect(0, 0, width, RefHeight), new Color(0f, 0f, 0f, 0.82f));

                Fill(new Rect(Margin, Margin - 8f, 8f, 72f), CrewTheme.Red);
                GUI.Label(new Rect(Margin + 26f, Margin - 20f, 600f, 80f), "CREW", pageTitle);
                // Measure the real title width: the fallback font is wider than the game's
                float titleWidth = pageTitle.CalcSize(new GUIContent("CREW")).x;
                GUI.Label(new Rect(Margin + 26f + Mathf.Max(354f, titleWidth + 24f), Margin + 4f, 400f, 40f), outfitPage ? "CLIMBER" : "MULTIPLAYER", pageSubtitle);
                var version = new GUIStyle(pageSubtitle) { alignment = TextAnchor.LowerRight, fontSize = 20 };
                GUI.Label(new Rect(width - Margin - 300f, Margin + 4f, 300f, 40f), "v" + Plugin.Version, version);
                Fill(new Rect(Margin, Margin + HeaderHeight - 60f, width - Margin * 2f, 2f), CrewTheme.Line);

                float top = Margin + HeaderHeight - 20f;
                float bottom = RefHeight - Margin;

                float y = top;
                foreach (Tab t in outfitPage ? new Tab[0] : PageTabs)
                {
                    string label = TabLabels[(int)t].ToUpperInvariant();
                    if (GUI.Button(new Rect(Margin, y, NavWidth, 54f), label, tab == t ? navSelected : navButton))
                    {
                        tab = t;
                        pageScroll = Vector2.zero;
                    }
                    y += 62f;
                }
                if (!outfitPage && !pageInRun && GUI.Button(new Rect(Margin, bottom - 136f, NavWidth, 72f), "CAMPAIGN", campaignButton))
                {
                    GoToCampaign();
                    return;
                }
                if (GUI.Button(new Rect(Margin, bottom - 54f, NavWidth, 54f), "BACK", bigButton))
                {
                    SetOpen(false);
                    return;
                }

                float left = Margin + NavWidth + 40f;
                var panel = new Rect(left, top, width - left - Margin, bottom - top);
                GUI.Box(panel, GUIContent.none);
                Fill(new Rect(panel.x, panel.y, panel.width, 2f), CrewTheme.Frame);
                var inner = new Rect(panel.x + 30f, panel.y + 26f, panel.width - 60f, panel.height - 52f);
                GUILayout.BeginArea(inner);
                GUILayout.Label(TabLabels[(int)tab].ToUpperInvariant(), pageSubtitle);
                GUILayout.Space(14);
                pageScroll = GUILayout.BeginScrollView(pageScroll);
                GUILayout.BeginVertical(GUILayout.MaxWidth(tab == Tab.Outfit ? inner.width - 20f : 1000f));
                DrawTabContent();
                GUILayout.EndVertical();
                GUILayout.EndScrollView();
                GUILayout.EndArea();
            }
            finally
            {
                GUI.matrix = oldMatrix;
            }
        }

        private void DrawOutfitWithPreview()
        {
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.MaxWidth(820f));
            DrawOutfitTab();
            GUILayout.EndVertical();
            GUILayout.Space(30);
            Rect previewRect = GUILayoutUtility.GetRect(360f, 520f, GUILayout.Width(360f), GUILayout.Height(520f));
            if (OutfitPreviewDrawer != null)
            {
                try
                {
                    OutfitPreviewDrawer(previewRect);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Outfit preview failed: " + e.Message);
                    OutfitPreviewDrawer = null;
                }
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        // Leaves the page for the game's campaign screen
        private void GoToCampaign()
        {
            M_Gamemode campaign = null;
            UI_Gamemode_Button campaignButton = null;
            foreach (UI_Gamemode_Button b in Resources.FindObjectsOfTypeAll<UI_Gamemode_Button>())
            {
                if (!b.gameObject.scene.IsValid() || b.gamemode == null)
                {
                    continue;
                }
                bool named = (b.gamemode.gamemodeName ?? "").ToLowerInvariant().Contains("campaign");
                bool bank = b.gamemode.GetRoachBankID() == "campaign";
                if (named || (bank && campaign == null))
                {
                    campaign = b.gamemode;
                    campaignButton = b;
                    if (named)
                    {
                        break;
                    }
                }
            }
            SetOpen(false);
            if (campaign == null)
            {
                Plugin.Log.LogWarning("Campaign gamemode not found in the main menu");
                return;
            }
            try
            {
                // Open the menu screen the gamemode buttons live on first
                foreach (UI_MenuButton menuButton in Resources.FindObjectsOfTypeAll<UI_MenuButton>())
                {
                    if (menuButton.gameObject.scene.IsValid() && menuButton.screen != null
                        && campaignButton.transform.IsChildOf(menuButton.screen.transform))
                    {
                        menuButton.OpenScreen();
                        break;
                    }
                }
                UI_GamemodeScreen screen = UI_GamemodeScreen.instance;
                if (screen == null)
                {
                    screen = Resources.FindObjectsOfTypeAll<UI_GamemodeScreen>().FirstOrDefault(s => s.gameObject.scene.IsValid());
                    if (screen != null)
                    {
                        screen.gameObject.SetActive(true);
                        screen = UI_GamemodeScreen.instance ?? screen;
                    }
                }
                if (screen == null)
                {
                    Plugin.Log.LogWarning("Campaign screen not found in the main menu");
                    return;
                }
                screen.Initialize(campaign);
                Plugin.Log.LogInfo("Opened the campaign screen (" + campaign.gamemodeName + ") from the Crew page");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't open the campaign screen: " + e.Message);
            }
        }

        private static void Fill(Rect r, Color c)
        {
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = old;
        }
    }
}
