// Spielerfigur für andere Spieler: schlanke hellgraue Gestalt mit dünner dunkler Kontur,
// kahlem Kopf, braunem Fellmantel (Hände in den Taschen) und nackten Beinen.
// Der Bauplan steht in AvatarSpec.txt.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace FamilyTimeOnline
{
    public class Avatar
    {
        public const float EyeHeight = 1.66f;
        public const float Outline = 0.016f;

        static readonly Color Skin = new Color(0.93f, 0.93f, 0.94f);
        static readonly Color Coat = new Color(0.72f, 0.45f, 0.23f);
        static readonly Color Dark = new Color(0.16f, 0.16f, 0.17f);

        public class SpecPart
        {
            public string Parent, Form, Material;
            public Vector3 Pos, Rot;
            public float[] P = new float[5];
            public bool Outlined;
        }
        public class SpecGroup { public string Name, Parent; public Vector3 Pos, Rot; }

        static Material skinMat, coatMat, darkMat, outlineMat;
        internal static Shader UsedShader;
        internal static Material OutlineMaterial { get { return outlineMat; } }
        static readonly Dictionary<string, Mesh> meshes = new Dictionary<string, Mesh>();
        static List<SpecGroup> groups;
        static List<SpecPart> parts;
        static Dictionary<string, List<Vector3>> profiles;
        public static string ShaderInfo = "";

        public GameObject Root;
        readonly Dictionary<string, Transform> joints = new Dictionary<string, Transform>();
        readonly Dictionary<string, Quaternion> rest = new Dictionary<string, Quaternion>();
        float walkPhase, walkAmount;
        readonly List<GameObject> handsL = new List<GameObject>(), handsR = new List<GameObject>();
        readonly Dictionary<string, Vector3> armPose = new Dictionary<string, Vector3>();
        byte carry;
        Vector3 targetPos;
        float targetYaw, targetPitch, scale = 1f;
        bool placed;
        float speed;

        static float F(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

        public static void ParseSpec(string text, out List<SpecGroup> g, out List<SpecPart> p)
        {
            Dictionary<string, List<Vector3>> pr;
            ParseSpec(text, out g, out p, out pr);
        }

        public static void ParseSpec(string text, out List<SpecGroup> g, out List<SpecPart> p, out Dictionary<string, List<Vector3>> pr)
        {
            g = new List<SpecGroup>(); p = new List<SpecPart>(); pr = new Dictionary<string, List<Vector3>>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] t = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (t[0] == "R" && t.Length >= 5)
                {
                    List<Vector3> list;
                    if (!pr.TryGetValue(t[1], out list)) { list = new List<Vector3>(); pr[t[1]] = list; }
                    list.Add(new Vector3(F(t[2]), F(t[3]), F(t[4])));
                }
                else if (t[0] == "G" && t.Length >= 9)
                    g.Add(new SpecGroup { Name = t[1], Parent = t[2], Pos = new Vector3(F(t[3]), F(t[4]), F(t[5])), Rot = new Vector3(F(t[6]), F(t[7]), F(t[8])) });
                else if (t[0] == "P" && t.Length >= 16)
                {
                    var sp = new SpecPart { Parent = t[1], Form = t[2], Material = t[3] };
                    sp.Pos = new Vector3(F(t[4]), F(t[5]), F(t[6]));
                    sp.Rot = new Vector3(F(t[7]), F(t[8]), F(t[9]));
                    for (int i = 0; i < 5; i++) sp.P[i] = F(t[10 + i]);
                    sp.Outlined = t[15] == "1";
                    p.Add(sp);
                }
            }
        }

        /// Erzeugt die Form. grow > 0 ergibt die etwas größere Hülle für die Kontur.
        public static ShapeData BuildShape(SpecPart sp, float grow, int seed)
        {
            return BuildShape(sp, grow, seed, profiles);
        }

        public static ShapeData BuildShape(SpecPart sp, float grow, int seed, Dictionary<string, List<Vector3>> pr)
        {
            float[] q = sp.P;
            if (sp.Form.StartsWith("lof:") && pr != null)
            {
                List<Vector3> rows;
                if (pr.TryGetValue(sp.Form.Substring(4), out rows))
                {
                    // Zwischen den Querschnitten verfeinern: glattere Form und feinere Fellflecken
                    var fine = new List<Vector3>();
                    for (int i = 0; i < rows.Count; i++)
                    {
                        fine.Add(rows[i]);
                        if (i + 1 < rows.Count && rows[i].y > 0 && rows[i + 1].y > 0)
                            for (int k = 1; k < 3; k++) fine.Add(Vector3.Lerp(rows[i], rows[i + 1], k / 3f));
                    }
                    return Shapes.Loft(fine, grow, grow > 0 ? 20 : 36, q[0] > 0 ? q[0] : 2.6f, grow <= 0 && q[1] > 0, seed);
                }
            }
            switch (sp.Form)
            {
                case "cap": return Shapes.Capsule(q[0] + grow, q[1] + 2 * grow);
                case "ell": return Shapes.Ellipsoid(q[0] + 2 * grow, q[1] + 2 * grow, q[2] + 2 * grow);
                case "fur":
                {
                    ShapeData d = Shapes.FurBox(q[0] + 2 * grow, q[1] + 2 * grow, q[2] + 2 * grow, q[3] + 2 * grow, q[4] + 2 * grow, grow > 0 ? 1 : 14, seed);
                    if (grow > 0) for (int i = 0; i < d.Vertices.Count; i++) d.Vertices[i] -= new Vector3(0, grow, 0);
                    return d;
                }
            }
            return Shapes.Ellipsoid(0.05f, 0.05f, 0.05f);
        }

        internal static Mesh ToMesh(ShapeData d, bool shaded)
        {
            var m = new Mesh();
            var colors = new List<Color32>();
            Vector3 light = new Vector3(0.3f, 0.85f, 0.45f).normalized;
            for (int i = 0; i < d.Normals.Count; i++)
            {
                float s = shaded ? (0.80f + 0.20f * Mathf.Clamp01(Vector3.Dot(d.Normals[i], light) * 0.5f + 0.5f)) * d.Tone[i] : 1f;
                byte b = (byte)Mathf.Clamp(s * 255f, 0f, 255f);
                colors.Add(new Color32(b, b, b, 255));
            }
            m.SetVertices(d.Vertices);
            m.SetNormals(d.Normals);
            m.SetColors(colors);
            m.SetTriangles(d.Triangles, 0);
            m.RecalculateBounds();
            return m;
        }

        internal static Material MakeMaterial(Shader sh, Color color, int cull)
        {
            var m = new Material(sh);
            m.color = color;
            m.SetInt("_SrcBlend", 1); m.SetInt("_DstBlend", 0);
            m.SetInt("_Cull", cull); m.SetInt("_ZWrite", 1); m.SetInt("_ZTest", 4);
            m.renderQueue = 2000;
            return m;
        }

        internal static bool EnsureAssets()
        {
            if (skinMat != null) return true;
            Shader sh = null;
            string[] names = { "Hidden/Internal-Colored", "Sprites/Default", "UI/Default", "Universal Render Pipeline/Lit" };
            foreach (string n in names) { sh = Shader.Find(n); if (sh != null) { ShaderInfo = n; break; } }
            if (sh == null) { ShaderInfo = "kein Shader gefunden"; Log.Write("Avatar: kein passender Shader gefunden."); return false; }
            Log.Write("Avatar-Shader: " + ShaderInfo);
            UsedShader = sh;
            ParseSpec(AvatarSpec.Text, out groups, out parts, out profiles);
            skinMat = MakeMaterial(sh, Skin, 2);
            coatMat = MakeMaterial(sh, Coat, 2);
            darkMat = MakeMaterial(sh, Dark, 2);
            outlineMat = MakeMaterial(sh, Dark, 1);   // nur Rückseiten: ergibt die Kontur
            return true;
        }

        static Mesh GetMesh(SpecPart sp, int index, bool outline)
        {
            string key = index + (outline ? "o" : "");
            Mesh m;
            if (!meshes.TryGetValue(key, out m))
            {
                m = ToMesh(BuildShape(sp, outline ? Outline : 0f, index + 1), !outline);
                meshes[key] = m;
            }
            return m;
        }

        static Material MaterialFor(string name)
        {
            if (name == "coat") return coatMat;
            if (name == "dark") return darkMat;
            return skinMat;
        }

        internal static GameObject AddRenderer(Transform parent, string name, Mesh mesh, Material mat, Vector3 pos, Vector3 rot)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(rot);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        public static Avatar Create(string name)
        {
            if (!EnsureAssets()) return null;
            var a = new Avatar();
            a.Root = new GameObject("FTO_Spieler_" + name);
            UnityEngine.Object.DontDestroyOnLoad(a.Root);
            a.joints["root"] = a.Root.transform;
            foreach (var g in groups)
            {
                Transform parent;
                if (!a.joints.TryGetValue(g.Parent, out parent)) parent = a.Root.transform;
                var go = new GameObject(g.Name);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = g.Pos;
                go.transform.localRotation = Quaternion.Euler(g.Rot);
                a.joints[g.Name] = go.transform;
                a.rest[g.Name] = go.transform.localRotation;
            }
            for (int i = 0; i < parts.Count; i++)
            {
                SpecPart sp = parts[i];
                Transform parent;
                if (!a.joints.TryGetValue(sp.Parent, out parent)) parent = a.Root.transform;
                GameObject body = AddRenderer(parent, "p" + i, GetMesh(sp, i, false), MaterialFor(sp.Material), sp.Pos, sp.Rot);
                GameObject line = sp.Outlined ? AddRenderer(parent, "o" + i, GetMesh(sp, i, true), outlineMat, sp.Pos, sp.Rot) : null;
                if (sp.Material == "hand")
                {
                    var list = sp.Parent.EndsWith("L") ? a.handsL : a.handsR;
                    list.Add(body); if (line != null) list.Add(line);
                    body.SetActive(false); if (line != null) line.SetActive(false);
                }
            }
            a.Root.SetActive(false);
            return a;
        }

        public void SetTarget(PlayerState s)
        {
            float eye = s.HeadOffset > 0.3f && s.HeadOffset < 4f ? s.HeadOffset : EyeHeight;
            scale = Mathf.Clamp(eye / EyeHeight, 0.4f, 2f);
            targetPos = new Vector3(s.X, s.Y - eye, s.Z);
            targetYaw = s.Yaw; targetPitch = s.Pitch;
            carry = s.Flags;
            if (!placed || (targetPos - Root.transform.position).sqrMagnitude > 400f)
            {
                Root.transform.position = targetPos;
                Root.transform.rotation = Quaternion.Euler(0, targetYaw, 0);
                placed = true;
            }
        }

        public void SetVisible(bool visible)
        {
            if (Root.activeSelf != visible) Root.SetActive(visible);
            if (!visible) placed = false;
        }

        public Vector3 HeadTop { get { return Root.transform.position + new Vector3(0, 1.92f * scale, 0); } }

        void Pose(string joint, float x, float y, float z)
        {
            Transform t; Quaternion r;
            if (joints.TryGetValue(joint, out t) && rest.TryGetValue(joint, out r)) t.localRotation = r * Quaternion.Euler(x, y, z);
        }

        public void Tick(float dt)
        {
            if (!Root.activeSelf) return;
            Transform t = Root.transform;
            Vector3 before = t.position;
            float k = 1f - Mathf.Exp(-12f * dt);
            t.position = Vector3.Lerp(before, targetPos, k);
            t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0, targetYaw, 0), k);
            t.localScale = new Vector3(scale, scale, scale);

            Vector3 moved = t.position - before; moved.y = 0;
            float v = dt > 0.0001f ? moved.magnitude / dt : 0f;
            speed = Mathf.Lerp(speed, v, 1f - Mathf.Exp(-8f * dt));
            walkAmount = Mathf.Lerp(walkAmount, Mathf.Clamp01(speed / 1.5f), 1f - Mathf.Exp(-10f * dt));
            walkPhase += dt * (4f + speed * 2.2f);
            float sn = Mathf.Sin(walkPhase), cs = Mathf.Cos(walkPhase), swing = sn * 26f * walkAmount;
            Pose("hipL", swing, 0, 0);
            Pose("hipR", -swing, 0, 0);
            // Knie beugt sich, während das Bein nach vorne schwingt (positive Drehung = Bein nach hinten)
            Pose("kneeL", Mathf.Max(0f, -cs) * 40f * walkAmount, 0, 0);
            Pose("kneeR", Mathf.Max(0f, cs) * 40f * walkAmount, 0, 0);
            ArmPose(true, swing, k);
            ArmPose(false, swing, k);
            float pitch = targetPitch > 180f ? targetPitch - 360f : targetPitch;
            Transform head;
            if (joints.TryGetValue("head", out head))
                head.localRotation = Quaternion.Slerp(head.localRotation, rest["head"] * Quaternion.Euler(Mathf.Clamp(pitch, -45f, 45f) * 0.7f, 0, 0), k);
        }


        /// Haltung eines Arms. Werte sind Drehungen zusätzlich zur Ruhehaltung aus dem Bauplan.
        /// Schulter belegt: Arm hoch, Hand neben dem Kopf (wie beim Tragen eines Stahlträgers).
        /// Mitte belegt: beide Arme halten den Gegenstand vorne. Sonst: Hände in den Taschen.
        public static void ArmTarget(bool left, byte flags, float swing, out Vector3 shoulder, out Vector3 elbow, out bool handVisible)
        {
            bool onShoulder = (flags & (left ? Proto.FlagCarryLeft : Proto.FlagCarryRight)) != 0;
            bool inHands = (flags & Proto.FlagCarryHand) != 0;
            float side = left ? 1f : -1f;   // positive z-Drehung zieht den linken Arm nach innen
            if (onShoulder) { shoulder = new Vector3(-78f, 0, -14f * side); elbow = new Vector3(-95f, 0, 0); handVisible = true; }
            else if (inHands) { shoulder = new Vector3(-55f, 0, 12f * side); elbow = new Vector3(-30f, 0, 0); handVisible = true; }
            else { shoulder = new Vector3((left ? -swing : swing) * 0.2f, 0, 0); elbow = Vector3.zero; handVisible = false; }
        }

        void ArmPose(bool left, float swing, float k)
        {
            Vector3 sh, el; bool hand;
            ArmTarget(left, carry, swing, out sh, out el, out hand);
            string sj = left ? "shL" : "shR", ej = left ? "elL" : "elR";
            // weich überblenden
            Vector3 curS, curE;
            if (!armPose.TryGetValue(sj, out curS)) curS = sh;
            if (!armPose.TryGetValue(ej, out curE)) curE = el;
            float b = 1f - Mathf.Exp(-10f * Time.unscaledDeltaTime);
            curS = Vector3.Lerp(curS, sh, b); curE = Vector3.Lerp(curE, el, b);
            armPose[sj] = curS; armPose[ej] = curE;
            Pose(sj, curS.x, curS.y, curS.z);
            Pose(ej, curE.x, curE.y, curE.z);
            // Hände erst zeigen, wenn sie ein Stück aus der Tasche sind
            bool show = hand && curE.x < -20f;
            foreach (var go in left ? handsL : handsR) if (go.activeSelf != show) go.SetActive(show);
        }

        public void Destroy()
        {
            if (Root != null) UnityEngine.Object.Destroy(Root);
            Root = null;
        }
    }
}
