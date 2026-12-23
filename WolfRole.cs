// Ein Spieler spielt Wolf Mama.
// - Der simulierende Spieler setzt sie jedes Bild auf die Position dieses Spielers und schaltet ihr eigenes
//   Verhalten ab. Über den normalen Wolf-Abgleich sehen alle anderen sie dort; ihre Laufanimation entsteht
//   aus der Bewegung (das Spiel misst die Geschwindigkeit ihrer Figur selbst).
// - Beim Wolf-Spieler selbst wird ihr Modell ausgeblendet (die Kamera steckt ja in ihr).
// - Bei allen anderen wird die Menschen-Figur dieses Spielers ausgeblendet.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class WolfRole
    {
        // eigener Grund (außerhalb der Werte des Spiels), damit wir keine Spiel-Sperre versehentlich aufheben
        const GAT.WolfMama.BehaviorSuppression Reason = (GAT.WolfMama.BehaviorSuppression)7;
        static bool suppressed; static GAT.WolfMama suppressedOn;
        static readonly List<Renderer> hiddenRenderers = new List<Renderer>();
        static Vector3 cur; static float curYaw; static bool hasCur;
        static float scale = -1f; static bool scalePending;
        static float nextFlags; static bool flagsOff; static GAT.WolfMama flagsOn;
        static GAT.RigidTransform ghostRig; static float nextGhost;
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        static GAT.RigidTransform Body(GAT.WolfMama wm)
        {
            var m = typeof(GAT.WolfMama).GetMethod("get__rigidTransform", Any);
            return m != null ? m.Invoke(wm, null) as GAT.RigidTransform : null;
        }

        static bool SetBodyFilter(GAT.RigidTransform rig, bool ghost)
        {
            var fPhys = typeof(GAT.RigidTransform).GetField("physics", Any);
            var fShape = typeof(GAT.RigidTransform).GetField("_shapeId", Any);
            if (fPhys == null || fShape == null) return false;
            var phys = fPhys.GetValue(rig) as GAT.Box3DManager;
            if (phys == null) return false;
            int shape = (int)fShape.GetValue(rig);
            var mask = (GAT.CPUCollisionMask)1;   // wie das Spiel bei getragenen Gegenständen
            if (ghost) phys.SetBoxFilter(shape, 0UL, 0UL);   // weder Zusammenstoß noch Abfragen (z. B. "Platz über dem Kopf")
            else phys.SetBoxFilter(shape, GAT.Box3DManager.GetMaskBits(mask), GAT.Box3DManager.GetCollisionMaskBits(mask));
            return true;
        }

        /// Wolf-Spieler: ihren Physik-Körper für mich unsichtbar machen. Er steht genau an meiner Stelle; sonst
        /// stoßen wir zusammen und das Spiel lässt mich nicht aus dem Schleichen aufstehen (kein Platz über dem Kopf).
        public static void GhostBody()
        {
            if (Time.unscaledTime < nextGhost) return;
            nextGhost = Time.unscaledTime + 1f;
            try
            {
                var wm = Mama;
                if (wm == null) return;
                var rig = Body(wm);
                if (rig == null || !rig.IsAlive || rig.IsCarried) return;
                if (ReferenceEquals(rig, ghostRig)) return;
                if (SetBodyFilter(rig, true)) { ghostRig = rig; Log.Write("Wolf Mama: Körper für den Wolf-Spieler durchlässig"); }
            }
            catch (Exception e) { Log.Write("Wolf Mama Körper: " + e.Message); nextGhost = Time.unscaledTime + 30f; }
        }

        static void UnghostBody()
        {
            var rig = ghostRig; ghostRig = null; nextGhost = 0f;
            if (rig == null) return;
            try { if (rig.IsAlive && !rig.IsCarried) SetBodyFilter(rig, false); }
            catch (Exception e) { Log.Write("Wolf Mama Körper zurück: " + e.Message); }
        }

        public static GAT.WolfMama Mama { get { try { return GAT.WolfMama.ActiveInstance; } catch { return null; } } }

        /// Position (Füße) von Wolf Mama in dieser Welt, falls vorhanden.
        public static bool TryGetPosition(out Vector3 pos, out Vector3 forward)
        {
            pos = Vector3.zero; forward = Vector3.forward;
            var wm = Mama;
            if (wm == null) return false;
            pos = wm.transform.position; forward = wm.transform.forward;
            return true;
        }

        /// Ihr eigenes Verhalten (Herumlaufen, Reagieren, Leerlauf-Animationen) aus- bzw. wieder einschalten.
        public static void Suppress(bool on)
        {
            var wm = Mama;
            if (wm != suppressedOn) suppressed = false;     // neue Welt geladen: neue Wolf Mama
            if (suppressed == on) return;
            if (wm == null) { if (!on) suppressed = false; return; }
            try { wm.SetBehaviorSuppressed(Reason, on); suppressed = on; suppressedOn = wm; }
            catch (Exception e) { Log.Write("Wolf Mama Verhalten: " + e.Message); }
            if (!on) hasCur = false;
        }

        /// Beim Wolf-Spieler: ihr Modell ausblenden (bzw. wieder zeigen).
        public static void HideLocal(bool hide)
        {
            try
            {
                if (hide && hiddenRenderers.Count > 0 && hiddenRenderers[0] == null) hiddenRenderers.Clear();   // alte Welt
                if (!hide)
                {
                    foreach (var r in hiddenRenderers) if (r != null) r.enabled = true;
                    hiddenRenderers.Clear();
                    return;
                }
                var wm = Mama;
                if (wm == null) return;
                foreach (var r in wm.GetComponentsInChildren<Renderer>(true))
                    if (r != null && r.enabled) { r.enabled = false; hiddenRenderers.Add(r); }
            }
            catch (Exception e) { Log.Write("Wolf Mama ausblenden: " + e.Message); }
        }

        public static bool Hidden { get { return hiddenRenderers.Count > 0 && hiddenRenderers[0] != null; } }
        public static bool IsSuppressed { get { return suppressed && suppressedOn != null && suppressedOn == Mama; } }

        /// Simulierender Spieler: Wolf Mama folgt dem Wolf-Spieler (feet = Fußposition, yaw in Grad).
        public static void Drive(Vector3 feet, float yaw, float dt)
        {
            var wm = Mama; var gat = GAT.World.gat;
            if (wm == null || gat == null) return;
            GAT.Handle fh = wm.FakeGATHandle;
            if (fh.isNull || !gat.IsHandleValid(fh)) return;
            if (scale < 0f)
            {
                if (!scalePending)
                {
                    scalePending = true;
                    gat.GetInstanceMatrixAsync(fh, m =>
                    {
                        scalePending = false;
                        if (m.HasValue) { Matrix4x4 v = m.Value; scale = new Vector3(v.m00, v.m10, v.m20).magnitude; if (scale <= 0.01f || scale > 100f) scale = 1f; }
                    });
                }
                return;
            }
            Suppress(true);
            FreezeOwnMovement(fh);
            // Sprünge (Teleport, Beitritt) direkt, sonst weich folgen
            if (!hasCur || (feet - cur).sqrMagnitude > 25f) { cur = feet; curYaw = yaw; hasCur = true; }
            else
            {
                float k = 1f - Mathf.Exp(-14f * dt);
                cur = Vector3.Lerp(cur, feet, k);
                float dy = ((yaw - curYaw) % 360f + 540f) % 360f - 180f;   // kürzester Drehweg
                curYaw += dy * (1f - Mathf.Exp(-10f * dt));
            }
            gat.SetInstanceMatrix(fh, Matrix4x4.TRS(cur, Quaternion.Euler(0f, curYaw, 0f), new Vector3(scale, scale, scale)), false, false);
        }

        /// Ihre eigene Lauf-Steuerung und ihre Kollision abschalten. Sonst schiebt sie den Spieler, der in ihr
        /// steht, und läuft gegen die gesetzte Position an (sieht aus, als würde sie dauernd laufen).
        /// Gilt beim Simulierenden und beim Wolf-Spieler selbst. Regelmäßig wiederholen (Welt neu geladen usw.).
        public static void FreezeOwnMovement() { var wm = Mama; if (wm != null) FreezeOwnMovement(wm.FakeGATHandle); }
        static void FreezeOwnMovement(GAT.Handle fh)
        {
            var gat = GAT.World.gat;
            if (gat == null || fh.isNull || Time.unscaledTime < nextFlags && flagsOff && flagsOn == Mama) return;
            if (!gat.IsHandleValid(fh)) return;
            nextFlags = Time.unscaledTime + 0.5f;
            try
            {
                gat.SetInstanceFlag(fh, GAT.GAT.InstanceFlags.Movement, false);
                gat.SetInstanceFlag(fh, GAT.GAT.InstanceFlags.Collision, false);
                flagsOff = true; flagsOn = Mama;
            }
            catch (Exception e) { Log.Write("Wolf Mama anhalten: " + e.Message); }
        }

        static void RestoreOwnMovement()
        {
            if (!flagsOff) return;
            flagsOff = false;
            try
            {
                var wm = Mama; var gat = GAT.World.gat;
                if (wm == null || gat == null || wm != flagsOn) return;
                GAT.Handle fh = wm.FakeGATHandle;
                if (fh.isNull || !gat.IsHandleValid(fh)) return;
                gat.SetInstanceFlag(fh, GAT.GAT.InstanceFlags.Collision, true);
                gat.SetInstanceFlag(fh, GAT.GAT.InstanceFlags.Movement, wm.MovementAlpha < 0.5f);   // Animator-Wert "Bewegung aus"
            }
            catch (Exception e) { Log.Write("Wolf Mama freigeben: " + e.Message); }
        }

        /// Rolle endet oder Welt wechselt: alles zurück.
        public static void Reset()
        {
            UnghostBody();
            RestoreOwnMovement();
            Suppress(false);
            HideLocal(false);
            hasCur = false; scale = -1f; scalePending = false;
        }

        /// Wolf-Spieler: zu ihr hin versetzen (dort, wo sie zuletzt war).
        public static bool TeleportPlayerToHer()
        {
            Vector3 pos, fwd;
            if (!TryGetPosition(out pos, out fwd)) return false;
            try
            {
                var pc = GAT.World.playerController;
                if (pc == null) return false;
                fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
                return pc.TeleportTo(pos + new Vector3(0f, 0.15f, 0f), new Nullable<Vector3>(fwd.normalized));
            }
            catch (Exception e) { Log.Write("Zu Wolf Mama versetzen: " + e.Message); return false; }
        }
    }
}
