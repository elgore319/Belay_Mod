using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Belay.Players.Avatar;
using UnityEngine;

/// Builds every climber part with the mod's own mesh code (MeshKit + AvatarDesign + LoreLooks), poses
/// them in a rest pose and writes one JSON per look (Unity design space, metres, pelvis at 0.95 m) for
/// build_blend.py. Nothing here changes the shapes: it only calls the same Build* functions the game does.
internal static class Program
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(float v) => v.ToString("0.#####", Inv);
    static string V(Vector3 v) => "[" + F(v.x) + "," + F(v.y) + "," + F(v.z) + "]";

    struct Frame
    {
        public Vector3 O, R, U, Fw;
        public static Frame Look(Vector3 o, Vector3 f, Vector3 up)
        {
            f = f.normalized;
            Vector3 r = Vector3.Cross(up, f).normalized;
            Vector3 u = Vector3.Cross(f, r);
            return new Frame { O = o, R = r, U = u, Fw = f };
        }
        public Vector3 Apply(Vector3 p) => O + R * p.x + U * p.y + Fw * p.z;
        public Vector3 Dir(Vector3 d) => R * d.x + U * d.y + Fw * d.z;
        public string Json => "{\"o\":" + V(O) + ",\"r\":" + V(R) + ",\"u\":" + V(U) + ",\"f\":" + V(Fw) + "}";
    }

    static readonly string[] SlotNames = { "Jacket", "JacketTrim", "Pants", "Webbing", "Metal", "Pack", "Glove", "Boot",
        "Visor", "Lamp", "Buff", "Helmet", "Rope", "Pad", "Flesh", "Accent" };

    static string MeshJson(Action<MeshKit> build, float zLength)
    {
        var k = new MeshKit(Slot.Count);
        build(k);
        var sb = new StringBuilder("{\"v\":[");
        for (int i = 0; i < k.Vertices.Count; i++)
        {
            Vector3 p = k.Vertices[i];
            p.z *= zLength; // limbs are built one unit long and stretched to the bone in game
            sb.Append(i > 0 ? "," : "").Append(F(p.x)).Append(',').Append(F(p.y)).Append(',').Append(F(p.z));
        }
        sb.Append("],\"n\":[");
        for (int i = 0; i < k.Normals.Count; i++)
        {
            Vector3 n = k.Normals[i];
            n.z /= zLength;
            n.Normalize();
            sb.Append(i > 0 ? "," : "").Append(F(n.x)).Append(',').Append(F(n.y)).Append(',').Append(F(n.z));
        }
        sb.Append("],\"uv\":[");
        for (int i = 0; i < k.UVs.Count; i++)
        {
            sb.Append(i > 0 ? "," : "").Append(F(k.UVs[i].x)).Append(',').Append(F(k.UVs[i].y));
        }
        sb.Append("],\"sub\":{");
        bool first = true;
        for (int s = 0; s < Slot.Count; s++)
        {
            if (k.Submeshes[s].Count == 0) continue;
            sb.Append(first ? "" : ",").Append('"').Append(SlotNames[s]).Append("\":[").Append(string.Join(",", k.Submeshes[s])).Append(']');
            first = false;
        }
        return sb.Append("}}").ToString();
    }

    static string Pixels(Color32[] px)
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < px.Length; i++)
        {
            sb.Append(i > 0 ? "," : "").Append(px[i].r).Append(',').Append(px[i].g).Append(',').Append(px[i].b).Append(',').Append(px[i].a);
        }
        return sb.Append(']').ToString();
    }

    static List<string> parts, bones;

    static void Part(string name, string bone, Frame f, Action<MeshKit> build, float zLength = 1f, string group = "", bool hidden = false)
    {
        parts.Add("{\"name\":\"" + name + "\",\"bone\":\"" + bone + "\",\"group\":\"" + group + "\",\"hidden\":" + (hidden ? "true" : "false")
            + ",\"frame\":" + f.Json + ",\"mesh\":" + MeshJson(build, zLength) + "}");
    }

    static void Bone(string name, string parent, Vector3 head, Vector3 tail, Vector3 up)
    {
        bones.Add("{\"name\":\"" + name + "\",\"parent\":" + (parent == null ? "null" : "\"" + parent + "\"")
            + ",\"head\":" + V(head) + ",\"tail\":" + V(tail) + ",\"up\":" + V(up) + "}");
    }

    static void Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : "out";
        Directory.CreateDirectory(outDir);
        Color player = new Color(1f, 0.45f, 0.2f); // the default player colour the preview tool uses
        for (int look = 0; look < LoreLooks.Count; look++)
        {
            if (LoreLooks.All[look].Model != null) continue; // game models (zombies, Soach): not ours
            Export(look, player, outDir);
        }

        // The team rope's 8x32 texture (RopeLook.Pixels), for the rope file.
        File.WriteAllText(Path.Combine(outDir, "rope.json"), "{\"w\":8,\"h\":32,\"px\":" + Pixels(Belay.Rope.RopeLook.Pixels()) + "}");
    }

    static void Export(int look, Color player, string outDir)
    {
        parts = new List<string>();
        bones = new List<string>();
        bool lore = LoreLooks.Valid(look);

        Vector3 pelvis = new Vector3(0, AvatarDesign.PelvisHeight, 0);
        Frame torso = Frame.Look(pelvis, Vector3.forward, Vector3.up);
        Vector3 neck = torso.Apply(new Vector3(0, AvatarDesign.NeckHeight, 0.01f));
        Bone("Root", null, Vector3.zero, new Vector3(0, 0, -0.3f), Vector3.up);
        Bone("Pelvis", "Root", pelvis, neck, Vector3.forward);
        Part("Torso", "Pelvis", torso, AvatarDesign.BuildTorso);
        if (lore)
        {
            Part("Extra_" + Clean(LoreLooks.All[look].Name), "Pelvis", torso, k => LoreLooks.BuildExtra(k, look));
        }

        Frame pack = Frame.Look(torso.Apply(AvatarDesign.PackOnBack), -torso.Fw, torso.U);
        Bone("Pack", "Pelvis", pack.O, pack.O + pack.U * 0.25f, pack.Fw);
        Part("Pack", "Pack", pack, AvatarDesign.BuildPack);
        Frame lid = Frame.Look(pack.Apply(AvatarDesign.PackLidHinge), pack.Fw, pack.U);
        Bone("PackLid", "Pack", lid.O, lid.O + lid.Fw * 0.15f, lid.U);
        Part("PackLid", "PackLid", lid, AvatarDesign.BuildPackLid);

        Frame head = Frame.Look(neck, Vector3.forward, Vector3.up);
        Bone("Head", "Pelvis", neck, neck + Vector3.up * 0.3f, Vector3.forward);
        if (lore)
        {
            Part("Head_" + Clean(LoreLooks.All[look].Name), "Head", head, k => LoreLooks.BuildHead(k, look));
        }
        else
        {
            string[] names = { "Helmet", "Beanie", "Hood", "Balaclava" };
            for (int s = 0; s < AvatarDesign.HeadStyles; s++)
            {
                int style = s;
                Part("Head_" + names[s], "Head", head, k => AvatarDesign.BuildHead(k, style), 1f, s == 0 ? "" : "Headgear options", s != 0);
            }
        }

        // Arms hang 30 degrees out from the body (A pose), elbows bending back; hands relaxed, backs outward.
        for (int side = -1; side <= 1; side += 2)
        {
            string s = side < 0 ? ".L" : ".R";
            bool left = side < 0;
            Vector3 shoulder = torso.Apply(new Vector3(side * AvatarDesign.ShoulderWidth, AvatarDesign.ShoulderHeight - 0.02f, 0));
            float a = 30f * Mathf.Deg2Rad;
            Vector3 dir = new Vector3(side * Mathf.Sin(a), -Mathf.Cos(a), 0);
            Vector3 outward = new Vector3(side * Mathf.Cos(a), Mathf.Sin(a), 0);
            Vector3 elbow = shoulder + dir * AvatarDesign.UpperArm;
            Vector3 wrist = elbow + dir * AvatarDesign.Forearm;
            Vector3 bend = Vector3.back;
            Bone("UpperArm" + s, "Pelvis", shoulder, elbow, bend);
            Part("UpperArm" + s, "UpperArm" + s, Frame.Look(shoulder, dir, bend), AvatarDesign.BuildUpperArm, AvatarDesign.UpperArm);
            Bone("Forearm" + s, "UpperArm" + s, elbow, wrist, bend);
            Part("Forearm" + s, "Forearm" + s, Frame.Look(elbow, dir, bend), AvatarDesign.BuildForearm, AvatarDesign.Forearm);
            Frame hand = Frame.Look(wrist, dir, outward);
            Bone("Hand" + s, "Forearm" + s, wrist, wrist + dir * 0.17f, outward);
            Part("Hand" + s, "Hand" + s, hand, k => AvatarDesign.BuildOpenHand(k, left));
            Part("Fist" + s, "Hand" + s, hand, k => AvatarDesign.BuildFist(k, left), 1f, "Fists (gripping)", true);
        }

        // Legs as the game stands them: feet flat at ankle height, so the knees bend slightly forward.
        for (int side = -1; side <= 1; side += 2)
        {
            string s = side < 0 ? ".L" : ".R";
            Vector3 hip = pelvis + new Vector3(side * AvatarDesign.HipWidth, -0.07f, 0);
            Vector3 foot = new Vector3(hip.x, AvatarDesign.AnkleHeight, 0);
            float A = AvatarDesign.Thigh, B = AvatarDesign.Shin;
            Vector3 to = foot - hip;
            float d = Mathf.Min(to.magnitude, (A + B) * 0.999f);
            Vector3 dirL = to.normalized;
            float cos = Mathf.Clamp((A * A + d * d - B * B) / (2 * A * d), -1, 1);
            float sin = Mathf.Sqrt(1 - cos * cos);
            Vector3 bend = Vector3.ProjectOnPlane(Vector3.forward, dirL).normalized;
            Vector3 knee = hip + (dirL * cos + bend * sin) * A;
            Vector3 ankle = hip + dirL * d;
            Vector3 kneeUp = Vector3.ProjectOnPlane(bend, (knee - hip).normalized).normalized;
            Vector3 shinUp = Vector3.ProjectOnPlane(bend, (ankle - knee).normalized).normalized;
            Bone("Thigh" + s, "Pelvis", hip, knee, kneeUp);
            Part("Thigh" + s, "Thigh" + s, Frame.Look(hip, knee - hip, kneeUp), AvatarDesign.BuildThigh, (knee - hip).magnitude);
            Bone("Shin" + s, "Thigh" + s, knee, ankle, shinUp);
            Part("Shin" + s, "Shin" + s, Frame.Look(knee, ankle - knee, shinUp), AvatarDesign.BuildShin, (ankle - knee).magnitude);
            Frame boot = Frame.Look(ankle, Vector3.forward, Vector3.up);
            Bone("Foot" + s, "Shin" + s, ankle, ankle + Vector3.forward * 0.15f, Vector3.up);
            Part("Boot" + s, "Foot" + s, boot, AvatarDesign.BuildBoot);
        }

        PixelTextures.Recipe[] recipes = LoreLooks.Recipes(look, player, null, null, null, null);
        var tex = new List<string>();
        for (int i = 0; i < Slot.Count; i++)
        {
            Color b = recipes[i].Base;
            tex.Add("{\"slot\":\"" + SlotNames[i] + "\",\"base\":" + V(new Vector3(b.r, b.g, b.b)) + ",\"px\":" + Pixels(PixelTextures.Generate(recipes[i], 101 + i * 7)) + "}");
        }

        bool skirt = lore && LoreLooks.SkirtShape(look, out _, out _, out _);
        string json = "{\"look\":" + look + ",\"name\":\"" + LoreLooks.All[look].Name + "\",\"blurb\":\"" + LoreLooks.All[look].Blurb.Replace("\"", "'")
            + "\",\"lamp\":" + "false" + ",\"coat\":" + (skirt ? "true" : "false")
            + ",\"texSize\":" + PixelTextures.Size + ",\"textures\":[" + string.Join(",", tex) + "],\"bones\":[" + string.Join(",", bones)
            + "],\"parts\":[" + string.Join(",", parts) + "]}";
        File.WriteAllText(Path.Combine(outDir, $"look{look:00}_{Clean(LoreLooks.All[look].Name)}.json"), json);
        Console.WriteLine($"look {look} {LoreLooks.All[look].Name}: {parts.Count} parts");
    }

    static string Clean(string s)
    {
        var sb = new StringBuilder();
        foreach (string w in s.Replace("'", "").Split(' ', '-'))
        {
            if (w.Length > 0) sb.Append(char.ToUpperInvariant(w[0])).Append(w.Substring(1));
        }
        return sb.ToString();
    }
}
