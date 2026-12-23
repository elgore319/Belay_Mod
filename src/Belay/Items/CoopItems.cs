using System;
using System.Collections.Generic;
using System.Text;
using Belay.Net;
using HarmonyLib;
using UnityEngine;

namespace Belay.Items
{
    /// <summary>
    /// The mod's own co-op items: copies of game item prefabs with new names and ids, registered as an extra asset
    /// database, so they save, drop and sync like any item. Sold in vending machines in co-op.
    /// </summary>
    public class CoopItems : MonoBehaviour
    {
        public const string DatabaseId = "belay";

        public class Definition
        {
            /// <summary>Asset id (prefabName and GameObject name). Never rename: saves refer to it.</summary>
            public string Id;
            public string DisplayName;
            /// <summary>Picks the game item to copy.</summary>
            public Func<Item_Object, bool> Template;
            /// <summary>Used when no game item matches <see cref="Template"/>.</summary>
            public Func<Item_Object, bool> Fallback;
            /// <summary>Changes the copied hand item (adds the item's own behaviour).</summary>
            public Action<HandItem> SetupHand;
            /// <summary>Changes the copied world item.</summary>
            public Action<Item_Object> SetupItem;
            public int Price = 3;
            /// <summary>Weight against the machine's other offers (theirs are usually 1).</summary>
            public float Chance = 1f;

            public Item_Object Prefab;
            public Sprite ButtonSprite;
        }

        public static readonly List<Definition> Definitions = new List<Definition>();

        public static CoopItems Instance { get; private set; }

        private static GameObject holder;
        private static bool registered;
        private static readonly Dictionary<Type, Sprite> buttonSprites = new Dictionary<Type, Sprite>();

        public static void Define(Definition definition)
        {
            Definitions.Add(definition);
        }

        public static Definition Find(string id)
        {
            foreach (Definition d in Definitions)
            {
                if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return d;
                }
            }
            return null;
        }

        private void Awake()
        {
            Instance = this;
            Harpoon.Define();
            Totem.Define();
        }

        private void Update()
        {
            if (!registered && CL_AssetManager.baseDatabase != null)
            {
                registered = true;
                try
                {
                    Register();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("Co-op items not registered: " + e);
                }
            }
        }

        private static void Register()
        {
            CL_AssetManager.InitializeAssetManager();
            WKAssetDatabase baseDb = CL_AssetManager.GetBaseAssetDatabase();
            if (baseDb == null)
            {
                Plugin.Log.LogWarning("Co-op items: no base asset database");
                return;
            }
            LogCatalog(baseDb);

            holder = new GameObject("Belay_ItemTemplates");
            holder.SetActive(false);
            DontDestroyOnLoad(holder);

            WKAssetDatabase db = ScriptableObject.CreateInstance<WKAssetDatabase>();
            db.id = DatabaseId;
            db.name = "Belay_Items";
            db.nullItemObject = baseDb.nullItemObject;

            foreach (Definition def in Definitions)
            {
                Item_Object template = FindTemplate(baseDb, def.Template) ?? FindTemplate(baseDb, def.Fallback);
                if (template == null)
                {
                    Plugin.Log.LogWarning("Co-op item " + def.Id + ": no game item to build it from");
                    continue;
                }
                try
                {
                    def.Prefab = Build(def, template);
                    db.itemPrefabs.Add(def.Prefab.gameObject);
                    Plugin.Log.LogInfo($"Co-op item {def.Id} built from {template.name}");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("Co-op item " + def.Id + " failed: " + e);
                }
            }
            if (db.itemPrefabs.Count > 0)
            {
                CL_AssetManager.AddNewDatabase(DatabaseId, db);
            }
        }

        private static Item_Object FindTemplate(WKAssetDatabase db, Func<Item_Object, bool> match)
        {
            if (match == null)
            {
                return null;
            }
            foreach (GameObject go in db.itemPrefabs)
            {
                Item_Object io = go != null ? go.GetComponent<Item_Object>() : null;
                if (io == null || io.itemData == null)
                {
                    continue;
                }
                try
                {
                    if (match(io))
                    {
                        return io;
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        private static Item_Object Build(Definition def, Item_Object template)
        {
            GameObject copy = Instantiate(template.gameObject, holder.transform);
            copy.name = def.Id;
            Item_Object io = copy.GetComponent<Item_Object>();
            Item data = io.itemData;
            data.itemName = def.DisplayName;
            data.prefabName = def.Id;
            data.itemAsset = io;
            data.unlockType = Item.UnlockType.none;
            data.respawnLimit = -1;
            data.respawnLimitFlagID = "";
            data.useFlags = false;

            HandItem handTemplate = template.itemData.handItemAsset;
            if (handTemplate != null)
            {
                GameObject handCopy = Instantiate(handTemplate.gameObject, holder.transform);
                handCopy.name = def.Id + "_Hand";
                HandItem hand = handCopy.GetComponent<HandItem>();
                data.handItemAsset = hand;
                def.SetupHand?.Invoke(hand);
            }
            def.SetupItem?.Invoke(io);
            return io;
        }

        /// <summary>One log line listing the game's items and their hand item types, to pick templates from.</summary>
        private static void LogCatalog(WKAssetDatabase db)
        {
            var sb = new StringBuilder("Game items: ");
            foreach (GameObject go in db.itemPrefabs)
            {
                Item_Object io = go != null ? go.GetComponent<Item_Object>() : null;
                if (io == null || io.itemData == null)
                {
                    continue;
                }
                HandItem hand = io.itemData.handItemAsset;
                sb.Append(io.itemData.prefabName).Append('=').Append(hand != null ? hand.GetType().Name : "-").Append("; ");
            }
            Plugin.Log.LogInfo(sb.ToString());
        }

        // ------------------------------------------------------------------ vending machines

        internal static bool InCoop => NetSession.Instance != null && NetSession.Instance.InLobby;

        internal static void AddToVendor(ENV_VendingMachine vendor)
        {
            if (vendor.purchaseList == null || vendor.fillFromPurchaseListInOrder)
            {
                return;
            }
            // Only general vendors that sell items, not special ones (disk vendors, single-offer machines).
            ENV_VendingMachine.Purchase sample = null;
            int items = 0;
            foreach (ENV_VendingMachine.Purchase p in vendor.purchaseList)
            {
                if (p == null)
                {
                    continue;
                }
                if (p.itemObject != null)
                {
                    items++;
                    sample = sample ?? p;
                    RememberSprite(p);
                }
                if (p.name != null && p.name.StartsWith("Belay_", StringComparison.Ordinal))
                {
                    return; // already added
                }
            }
            if (sample == null || items < 3)
            {
                return;
            }
            foreach (Definition def in Definitions)
            {
                if (def.Prefab == null)
                {
                    continue;
                }
                Sprite sprite = def.ButtonSprite != null ? FitButtonSprite(def, vendor) : SpriteFor(def) ?? sample.purchaseSprite;
                vendor.purchaseList.Add(new ENV_VendingMachine.Purchase
                {
                    name = def.Id,
                    chance = def.Chance,
                    spawnSettings = new SpawnTable.SpawnSettings(),
                    itemObject = def.Prefab,
                    spawnAssets = new List<GameObject>(),
                    price = def.Price,
                    purchaseSprite = sprite,
                    requiredItemTag = "",
                    competitive = true,
                    ignoreUnlocked = true,
                });
            }
        }

        private static readonly Dictionary<Sprite, Rect> opaqueRects = new Dictionary<Sprite, Rect>();
        private static readonly Dictionary<Definition, Sprite> fittedButtons = new Dictionary<Definition, Sprite>();

        // Our own button art is drawn at hand size; shrink it to match the machine's item pictures.
        private static Sprite FitButtonSprite(Definition def, ENV_VendingMachine vendor)
        {
            if (fittedButtons.TryGetValue(def, out Sprite fitted) && fitted != null)
            {
                return fitted;
            }
            try
            {
                var heights = new List<float>();
                var widths = new List<float>();
                foreach (ENV_VendingMachine.Purchase p in vendor.purchaseList)
                {
                    if (p?.itemObject == null || p.purchaseSprite == null || p.purchaseSprite == def.ButtonSprite)
                    {
                        continue;
                    }
                    Rect r = OpaqueRect(p.purchaseSprite);
                    if (r.width > 0 && r.height > 0)
                    {
                        heights.Add(r.height / p.purchaseSprite.pixelsPerUnit);
                        widths.Add(r.width / p.purchaseSprite.pixelsPerUnit);
                    }
                }
                if (heights.Count == 0)
                {
                    return def.ButtonSprite;
                }
                heights.Sort();
                widths.Sort();
                float wantH = heights[heights.Count / 2], wantW = widths[widths.Count / 2];
                Sprite art = def.ButtonSprite;
                Rect own = OpaqueRect(art);
                if (own.width <= 0 || own.height <= 0)
                {
                    own = new Rect(0, 0, art.rect.width, art.rect.height);
                }
                float ppu = Mathf.Max(own.height / wantH, own.width / wantW);
                Rect crop = new Rect(art.rect.x + own.x, art.rect.y + own.y, own.width, own.height);
                fitted = Sprite.Create(art.texture, crop, new Vector2(0.5f, 0.5f), ppu, 0, SpriteMeshType.FullRect);
                fitted.name = art.name + "_Vendor";
                fittedButtons[def] = fitted;
                return fitted;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Couldn't fit a vending button picture: " + e.Message);
                return def.ButtonSprite;
            }
        }

        // Pixel box of a sprite's visible part, read back from the GPU since game textures aren't readable.
        private static Rect OpaqueRect(Sprite sprite)
        {
            if (opaqueRects.TryGetValue(sprite, out Rect cached))
            {
                return cached;
            }
            Rect result = Rect.zero;
            Texture2D tex = sprite.texture;
            Rect area = sprite.rect;
            try
            {
                if (sprite.packed)
                {
                    area = sprite.textureRect;
                }
            }
            catch (Exception)
            {
            }
            int w = Mathf.RoundToInt(area.width), h = Mathf.RoundToInt(area.height);
            if (tex != null && w > 0 && h > 0)
            {
                RenderTexture rt = null;
                RenderTexture before = RenderTexture.active;
                var read = new Texture2D(w, h, TextureFormat.RGBA32, false);
                try
                {
                    Color32[] px;
                    if (tex.isReadable)
                    {
                        Color[] c = tex.GetPixels(Mathf.RoundToInt(area.x), Mathf.RoundToInt(area.y), w, h);
                        px = new Color32[c.Length];
                        for (int i = 0; i < c.Length; i++)
                        {
                            px[i] = c[i];
                        }
                    }
                    else
                    {
                        rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
                        Graphics.Blit(tex, rt);
                        RenderTexture.active = rt;
                        read.ReadPixels(new Rect(area.x, area.y, w, h), 0, 0, false);
                        read.Apply(false);
                        px = read.GetPixels32();
                    }
                    int minX = w, minY = h, maxX = -1, maxY = -1;
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            if (px[y * w + x].a > 25)
                            {
                                minX = Mathf.Min(minX, x);
                                maxX = Mathf.Max(maxX, x);
                                minY = Mathf.Min(minY, y);
                                maxY = Mathf.Max(maxY, y);
                            }
                        }
                    }
                    if (maxX >= minX && maxY >= minY)
                    {
                        result = new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
                    }
                }
                finally
                {
                    RenderTexture.active = before;
                    if (rt != null)
                    {
                        RenderTexture.ReleaseTemporary(rt);
                    }
                    UnityEngine.Object.Destroy(read);
                }
            }
            opaqueRects[sprite] = result;
            return result;
        }

        private static void RememberSprite(ENV_VendingMachine.Purchase p)
        {
            HandItem hand = p.itemObject.itemData?.handItemAsset;
            if (hand != null && p.purchaseSprite != null && !buttonSprites.ContainsKey(hand.GetType()))
            {
                buttonSprites[hand.GetType()] = p.purchaseSprite;
            }
        }

        private static Sprite SpriteFor(Definition def)
        {
            HandItem hand = def.Prefab.itemData.handItemAsset;
            if (hand != null && buttonSprites.TryGetValue(hand.GetType(), out Sprite s))
            {
                return s;
            }
            return def.Prefab.itemData.normalSprite;
        }
    }

    [HarmonyPatch(typeof(ENV_VendingMachine), "GenerateOptions")]
    internal static class VendorOffersPatch
    {
        [HarmonyPrefix]
        private static void Prefix(ENV_VendingMachine __instance)
        {
            if (!CoopItems.InCoop)
            {
                return;
            }
            try
            {
                CoopItems.AddToVendor(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Co-op items not added to a vendor: " + e.Message);
            }
        }
    }
}
