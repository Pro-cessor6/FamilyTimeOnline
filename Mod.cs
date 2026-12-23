// Hauptkomponente: Netzwerk-Ablauf, Fenster (Server / Spieler & Chat / Welpen-Test), Avatare.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using UnityEngine;

namespace FamilyTimeOnline
{
    class HubRow
    {
        public string Address;
        public bool FromHubFile;      // aus hub.txt: lässt sich nicht entfernen
        public HubStatus Status;
        public volatile bool Querying;
    }

    class Remote
    {
        public RemoteInfo Info;
        public Avatar Avatar;
        public bool AvatarFailed;
        public bool Show;
        public PunishShow Fx;      // wird gerade mit Effekt entfernt
    }

    public partial class OnlineMod : MonoBehaviour
    {
        const string SyncSaveName = "online_sync";
        const string JoinSaveName = "online_welt";

        Config cfg;
        readonly NetClient net = new NetClient();
        readonly Dictionary<int, Remote> remotes = new Dictionary<int, Remote>();
        readonly List<HubRow> rows = new List<HubRow>();
        HubRow selectedHub;
        string roomNameInput = "";
        bool confirmDelete;
        readonly List<string> chat = new List<string>();
        string buildId = "";

        // Fenster
        bool open;
        int tab;
        KeyCode toggleKey = KeyCode.F8;
        string addressInput = "", passwordInput = "", chatInput = "", status = "", alphaInput = "";
        volatile bool alphaBusy; volatile NetClient.AlphaResult alphaResult;
        float statusUntil;
        int serverScroll, chatScroll;
        float nextRefresh;
        float lastChatTime = -100f;
        UnityEngine.EventSystems.BaseInputModule blockedModule;
        bool hintShown;
        float startTime;

        // Netz
        float nextState, nextPing;
        string connectedAddress = "";

        // Welt auf dem Server und Live-Abgleich
        enum Role { None, Simulator, Mirror }
        Role role = Role.None;
        bool synced;            // dieser Spieler hat den Server-Stand geladen oder selbst hochgeladen
        bool uploadBusy;
        float worldProgress = -1f;
        string worldStatus = "";
        bool confirmLoad, confirmUpload, confirmTake;
        float nextLockTry, nextDelta, nextFull, nextHold;
        int syncErrors;
        bool wasSleeping; DateTime sleepStarted; float nightCheckAt = -1f;

        // Welpen-Test
        float fps, fpsAccum; int fpsFrames; float fpsTimer;
        string testStatus = "";
        int benchStep = -1, benchPhase; float benchTimer; int benchFrames; float benchWorst;
        int spawnQueue;
        bool confirmTest;
        static readonly int[] BenchTargets = { 1000, 2500, 5000, 10000, 20000, 30000, 40000 };
        readonly List<string> benchLines = new List<string>();

        // Rauswurf mit Effekt und Zurücksetzen
        PunishShow selfFx; Avatar selfAvatar; float selfFxEnd = -1f; bool selfLocked;
        Transform camMoved; Vector3 camSavedPos; Quaternion camSavedRot; Vector3 fxCamDir = Vector3.forward;
        int kickMenu;                 // Spieler, für den das Rauswurf-Menü offen ist
        HistoryData history; float historyAt = -100f;
        string suspect = "";          // Spieler, vor dessen Ankunft zurückgesetzt werden soll
        int histScroll, confirmRestore;
        bool reloadPending;

        // Wolf Mama als Spieler, gemeinsames Schlafen
        float pupClickAt = -10f; bool pupClickWas;
        int pupInviteFrom; string pupInviteName = ""; float pupInviteAt; bool pupSimActive, pupCarriedLock; Vector3 pupLastCarried; int[] prevPups = new int[0];
        int prevWolf, wolfInviteFrom; string wolfInviteName = ""; float wolfInviteAt, nextWolfHide, nextGrowth;
        float awaitMorningUntil = -1f; bool morningWorldReady;
        readonly Dictionary<int, int> playerProto = new Dictionary<int, int>();   // Mod-Version der Mitspieler
        bool IsCurrent(int id) { int p; return id == net.MyId || (playerProto.TryGetValue(id, out p) && p >= 6); }

        void Awake()
        {
            cfg = Config.Load(Log.ModFolder);
            AlphaUpdate.CleanupOld();
            if (cfg.Language == "en") L.En = true;
            else if (cfg.Language == "de") L.En = false;
            else { try { L.En = Application.systemLanguage != SystemLanguage.German; } catch { L.En = false; } }
            try { toggleKey = (KeyCode)Enum.Parse(typeof(KeyCode), cfg.ToggleKey, true); } catch { toggleKey = KeyCode.F8; }
            foreach (string h in cfg.Hubs) rows.Add(new HubRow { Address = h, FromHubFile = true });
            foreach (var s in cfg.Servers)
            {
                bool dup = false;
                foreach (var r in rows) if (r.Address == s.Address) dup = true;
                if (!dup) rows.Add(new HubRow { Address = s.Address });
            }
            Log.Write("Hubs: " + rows.Count + " (" + cfg.Hubs.Count + " aus hub.txt)");
            buildId = Bridge.BuildId();
            startTime = Time.unscaledTime;
            Log.Write("Bereit. Spiel-Kennung: " + buildId + ", Taste: " + toggleKey);
        }

        void OnDestroy() { net.Disconnect(null); }
        void OnApplicationQuit() { net.Disconnect(null); }

        void SetStatus(string s) { status = s; statusUntil = Time.unscaledTime + 8f; Log.Write(s); }

        void AddChat(string line)
        {
            chat.Add(line);
            if (chat.Count > 200) chat.RemoveAt(0);
            chatScroll = 100000;
            lastChatTime = Time.unscaledTime;
        }

        string NameOf(int id)
        {
            Remote r;
            return remotes.TryGetValue(id, out r) ? r.Info.Name : "?";
        }

        // ------------------------------------------------------------ Ablauf

        void Update()
        {
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;
            RestoreCamera();
            try { TickAlpha(); } catch (Exception e) { LogErr("Alpha: " + e.Message); alphaBusy = false; }
            try { PumpNetwork(); } catch (Exception e) { Log.Write("Netzwerkfehler: " + e); }

            if (net.Connected)
            {
                if (now >= nextState && selfFx == null) { nextState = now + 1f / 15f; SendState(); }
                if (now >= nextPing) { nextPing = now + 2f; net.SendPing(); }
            }

            bool playing = Bridge.IsPlaying() || SleepSync.Holding;
            int seed = playing ? Bridge.Seed() : 0;
            try { TickSleep(now, playing, seed); } catch (Exception e) { LogErr("Schlafen: " + e.Message); }
            try { TickWolf(now, dt, playing, seed); } catch (Exception e) { LogErr("Wolf Mama: " + e.Message); }
            try { TickEmotes(); } catch { }
            try { TickPup(now, dt, playing, seed); } catch (Exception e) { LogErr("Welpen-Spieler: " + e.Message); }
            try { TickSync(now, playing, seed); } catch (Exception e) { LogErr("Abgleich-Fehler: " + e); }
            foreach (var r in remotes.Values)
            {
                if (r.Info.Id == net.MyId) continue;
                bool show = net.Connected && playing && r.Info.HasState && (r.Info.State.Flags & Proto.FlagInWorld) != 0 && r.Info.State.Seed == seed;
                // spielt Wolf Mama oder einen Welpen: keine Menschen-Figur
                if ((r.Info.Id == net.WolfPlayer || net.IsPupPlayer(r.Info.Id)) && r.Fx == null) show = false;
                if (r.Fx != null) { r.Fx.Tick(now, dt); if (r.Fx.Done) { r.Fx = null; r.AvatarFailed = true; if (r.Avatar != null) { r.Avatar.Destroy(); r.Avatar = null; } } }
                r.Show = show;
                if (show && r.Avatar == null && !r.AvatarFailed)
                {
                    try { r.Avatar = Avatar.Create(r.Info.Name); } catch (Exception e) { Log.Write("Avatar-Fehler: " + e); }
                    if (r.Avatar == null) r.AvatarFailed = true;
                }
                if (r.Avatar == null) continue;
                try
                {
                    if (show) r.Avatar.SetTarget(r.Info.State);
                    r.Avatar.SetVisible(show);
                    r.Avatar.Tick(dt);
                    if (show && r.Fx != null) r.Fx.Apply(r.Avatar);
                }
                catch (Exception e) { Log.Write("Avatar-Fehler: " + e.Message); r.Avatar = null; r.AvatarFailed = true; }
            }

            // FPS
            fpsAccum += dt; fpsFrames++; fpsTimer += dt;
            if (fpsTimer >= 0.5f) { fps = fpsFrames / Mathf.Max(fpsAccum, 0.0001f); fpsAccum = 0; fpsFrames = 0; fpsTimer = 0; }

            try { TickSelfFx(now, dt); } catch (Exception e) { LogErr("Effekt: " + e.Message); EndSelfFx(); }
            try { TickTest(dt, playing); } catch (Exception e) { testStatus = L.T("Fehler: ", "Error: ") + e.Message; benchStep = -1; spawnQueue = 0; }

            if (open && tab == 0 && now >= nextRefresh) RefreshAll();
        }

        void LateUpdate()
        {
            if (!open) return;
            try { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; } catch { }
        }

        // ------------------------------------------------------------ Gemeinsames Schlafen

        /// Andere Spieler in derselben Welt (ohne mich).
        List<Remote> OthersInWorld(int seed)
        {
            var list = new List<Remote>();
            foreach (var r in remotes.Values)
                if (r.Info.Id != net.MyId && r.Fx == null && IsCurrent(r.Info.Id) && r.Info.HasState && (r.Info.State.Flags & Proto.FlagInWorld) != 0 && r.Info.State.Seed == seed) list.Add(r);
            return list;
        }

        void TickSleep(float now, bool playing, int seed)
        {
            if (!net.Connected || !synced || !playing) { if (SleepSync.Holding && !net.Connected) SleepSync.ReleaseAll(); return; }
            var others = OthersInWorld(seed);
            SleepSync.Tick(others.Count > 0);
            // Welpen-Zuwachs: der Simulierende stellt ihn laufend ein
            if (net.IsSim && now >= nextGrowth) { nextGrowth = now + 5f; SleepSync.ApplyGrowth(others.Count + 1, net.PupCap); }
            if (SleepSync.Holding)
            {
                bool allAsleep = true;
                foreach (var r in others) if ((r.Info.State.Flags & Proto.FlagSleeping) == 0) { allAsleep = false; break; }
                if (allAsleep)
                {
                    if (net.IsSim) SleepSync.ApplyGrowth(others.Count + 1, net.PupCap);
                    else awaitMorningUntil = now + 180f;    // danach den Morgen-Stand des Simulierenden laden
                    SleepSync.ReleaseAll();
                }
            }
            // Nacht vorbei: Morgen-Stand holen (erst wenn die eigene Schlaf-Szene durch ist)
            if (morningWorldReady && Bridge.IsPlaying() && !Bridge.IsSleeping() && !net.IsSim)
            {
                morningWorldReady = false;
                worldProgress = 0f; worldStatus = L.T("Lade den neuen Morgen ...", "Loading the new morning ...");
                AddChat(L.T("* Neuer Tag: lade den Stand des simulierenden Spielers.", "* New day: loading the simulating player's world."));
                net.RequestWorld();
            }
        }

        // ------------------------------------------------------------ Spieler als Welpe

        void TickPup(float now, float dt, bool playing, int seed)
        {
            if (pupInviteFrom != 0 && now - pupInviteAt > 60f) { net.PupAnswer(false); pupInviteFrom = 0; }
            bool inWorld = net.Connected && synced && playing;
            // Simulierender: Welpen steuern
            if (inWorld && role == Role.Simulator)
            {
                var players = new Dictionary<int, KeyValuePair<Vector3, float>>();
                foreach (int id in net.PupPlayers)
                {
                    if (id == net.MyId)
                    {
                        Camera cam = null; try { cam = Camera.main; } catch { }
                        if (cam != null && !pupCarriedLock) players[id] = new KeyValuePair<Vector3, float>(cam.transform.position - new Vector3(0, Bridge.HeadOffset(), 0), cam.transform.eulerAngles.y);
                        else if (pupCarriedLock) players[id] = new KeyValuePair<Vector3, float>(PupRole.CarriedPos, 0f);
                        continue;
                    }
                    Remote r;
                    if (!remotes.TryGetValue(id, out r) || !r.Info.HasState || r.Fx != null) continue;
                    var st = r.Info.State;
                    if ((st.Flags & Proto.FlagInWorld) == 0 || st.Seed != seed) continue;
                    float eye = st.HeadOffset > 0.2f && st.HeadOffset < 4f ? st.HeadOffset : PupRole.EyeHeight;
                    players[id] = new KeyValuePair<Vector3, float>(new Vector3(st.X, st.Y - eye, st.Z), st.Yaw);
                }
                PupRole.TickSim(players, dt, net.SendEdit);
                pupSimActive = true;
            }
            else if (pupSimActive) { PupRole.ReleaseAll(); pupSimActive = false; }

            // Ich selbst als Welpe
            bool mePup = inWorld && net.IsPupPlayer(net.MyId);
            PupRole.SetSmall(mePup);
            PupRole.Link mine;
            bool carried = mePup && PupRole.Links.TryGetValue(net.MyId, out mine) && mine.Carried;
            if (carried)
            {
                PupRole.PollCarriedPos(PupRole.Links[net.MyId].Sim, net.IsSim);
                if (PupRole.CarriedKnown) pupLastCarried = PupRole.CarriedPos;
                if (!pupCarriedLock) { Bridge.SetCarriedLock(true); pupCarriedLock = true; Log.Write("Welpen-Spieler: werde getragen"); }
            }
            else if (pupCarriedLock)
            {
                Bridge.SetCarriedLock(false); pupCarriedLock = false;
                if (mePup && PupRole.CarriedKnown)
                {
                    try { var pc = GAT.World.playerController; if (pc != null) pc.TeleportTo(pupLastCarried + new Vector3(0f, 0.1f, 0f), new Nullable<Vector3>()); } catch (Exception e) { Log.Write("Absetzen: " + e.Message); }
                }
                PupRole.ForgetCarried();
                Log.Write("Welpen-Spieler: abgesetzt");
            }
        }

        // ------------------------------------------------------------ Wolf Mama als Spieler

        void TickWolf(float now, float dt, bool playing, int seed)
        {
            int w = net.Connected ? net.WolfPlayer : 0;
            if (w != prevWolf)
            {
                if (prevWolf != 0) WolfRole.Reset();
                if (w == net.MyId && playing) WolfRole.TeleportPlayerToHer();
                prevWolf = w;
                nextWolfHide = 0f;
            }
            if (wolfInviteFrom != 0 && now - wolfInviteAt > 60f) { net.WolfAnswer(false); wolfInviteFrom = 0; }
            Sync.WolfPlayerControlled = w != 0;
            if (w == 0 || !playing) return;
            // Wolf-Spieler: ihr Modell bei mir ausblenden (auch nach dem Neuladen der Welt), und nicht mit ihr zusammenstoßen
            if (w == net.MyId) { WolfRole.FreezeOwnMovement(); WolfRole.GhostBody(); }
            // Wolf Mama beim Wolf-Spieler selbst ausblenden
            if (now >= nextWolfHide)
            {
                nextWolfHide = now + 1f;
                bool hide = w == net.MyId;
                if (hide && !WolfRole.Hidden) WolfRole.HideLocal(true);
                else if (!hide && WolfRole.Hidden) WolfRole.HideLocal(false);
            }
            // Simulierender: sie folgt dem Wolf-Spieler
            if (role == Role.Simulator)
            {
                if (w == net.MyId)
                {
                    Camera cam = null; try { cam = Camera.main; } catch { }
                    if (cam != null) WolfRole.Drive(cam.transform.position - new Vector3(0, Bridge.HeadOffset(), 0), cam.transform.eulerAngles.y, dt);
                }
                else
                {
                    Remote r;
                    if (remotes.TryGetValue(w, out r) && r.Info.HasState && (r.Info.State.Flags & Proto.FlagInWorld) != 0 && r.Info.State.Seed == seed)
                    {
                        var st = r.Info.State;
                        float eye = st.HeadOffset > 0.3f && st.HeadOffset < 4f ? st.HeadOffset : Avatar.EyeHeight;
                        WolfRole.Drive(new Vector3(st.X, st.Y - eye, st.Z), st.Yaw, dt);
                    }
                }
            }
            else if (WolfRole.IsSuppressed) WolfRole.Suppress(false);
        }

        // ------------------------------------------------------------ Rauswurf-Effekt

        void StartSelfFx()
        {
            Camera cam = null; try { cam = Camera.main; } catch { }
            Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
            Vector3 ground = eye - new Vector3(0, Bridge.HeadOffset(), 0);
            if (cam != null) { fxCamDir = cam.transform.forward; fxCamDir.y = 0; }
            if (fxCamDir.sqrMagnitude < 0.01f) fxCamDir = Vector3.forward;
            fxCamDir.Normalize();
            selfFx = new PunishShow(ground, net.MyId, Time.unscaledTime, true);
            try { selfAvatar = Avatar.Create(cfg.PlayerName.Length > 0 ? cfg.PlayerName : "ich"); } catch (Exception e) { Log.Write("Effekt-Figur: " + e.Message); }
            SetOpen(false);
            Bridge.SetPunishMode(true); selfLocked = true;
            selfFxEnd = -1f;
            Log.Write("Rauswurf-Effekt gestartet");
        }

        void TickSelfFx(float now, float dt)
        {
            if (selfFx == null)
            {
                if (selfFxEnd > 0f && now - selfFxEnd > 4f) selfFxEnd = -1f;
                return;
            }
            selfFx.Tick(now, dt);
            if (selfAvatar != null)
            {
                selfAvatar.SetVisible(true);
                selfAvatar.Tick(dt);        // Arme und Beine zappeln (die Figur "läuft" durch das Herumfliegen)
                selfFx.Apply(selfAvatar);
            }
            // Sicherheitsnetz: nie länger als vorgesehen gesperrt
            if (selfFx.Done || now - selfFx.Start > Proto.PunishTotal() + 8f) EndSelfFx();
        }

        void EndSelfFx()
        {
            if (selfFx != null) selfFx.Dispose();
            selfFx = null;
            if (selfAvatar != null) selfAvatar.Destroy();
            selfAvatar = null;
            RestoreCamera();
            if (selfLocked) { Bridge.SetPunishMode(false); selfLocked = false; }
            selfFxEnd = Time.unscaledTime;
        }

        /// Kamera schaut von außen auf die eigene Figur (nur während des Effekts, kurz vor dem Zeichnen).
        void FxCamera()
        {
            if ((selfFx == null || selfFx.Done) && pupCarriedLock && PupRole.CarriedKnown)
            {
                // Welpen-Spieler wird getragen: Kamera fährt im Welpen mit (Blickrichtung bleibt frei)
                Camera pc = null; try { pc = Camera.main; } catch { }
                if (pc == null) return;
                if (camMoved == null) { camMoved = pc.transform; camSavedPos = pc.transform.position; camSavedRot = pc.transform.rotation; }
                pc.transform.position = PupRole.CarriedPos + new Vector3(0f, 0.5f, 0f);
                return;
            }
            if (selfFx == null || selfFx.Done) return;
            Camera cam = null; try { cam = Camera.main; } catch { }
            if (cam == null) return;
            Transform t = cam.transform;
            if (camMoved == null) { camMoved = t; camSavedPos = t.position; camSavedRot = t.rotation; }
            Vector3 focus = selfFx.Pos + new Vector3(0, 1f, 0);
            Vector3 eye = selfFx.Ground - fxCamDir * 9.5f + new Vector3(0, 5.5f, 0);
            t.position = eye;
            t.rotation = Quaternion.LookRotation((focus - eye).normalized);
        }

        void RestoreCamera()
        {
            if (camMoved == null) return;
            try { camMoved.position = camSavedPos; camMoved.rotation = camSavedRot; } catch { }
            camMoved = null;
        }

        Action<UnityEngine.Rendering.ScriptableRenderContext, List<Camera>> fxCamHook;
        void OnEnable()
        {
            fxCamHook = (c, l) => { try { FxCamera(); } catch { } };
            try { UnityEngine.Rendering.RenderPipelineManager.beginContextRendering += fxCamHook; } catch (Exception e) { Log.Write("Effekt-Kamera: " + e.Message); }
        }
        void OnDisable()
        {
            try { UnityEngine.Rendering.RenderPipelineManager.beginContextRendering -= fxCamHook; } catch { }
            if (selfLocked) Bridge.SetPunishMode(false);
        }

        void SendState()
        {
            var s = new PlayerState();
            Camera cam = null;
            bool playing = Bridge.IsPlaying() || SleepSync.Holding;
            try { cam = Camera.main; } catch { }
            if (playing && cam != null)
            {
                Vector3 p = cam.transform.position; Vector3 e = cam.transform.eulerAngles;
                s.X = p.x; s.Y = p.y; s.Z = p.z; s.Yaw = e.y; s.Pitch = e.x;
                s.HeadOffset = Bridge.HeadOffset();
                if (pupCarriedLock && PupRole.CarriedKnown) { Vector3 cp = PupRole.CarriedPos; s.X = cp.x; s.Y = cp.y + s.HeadOffset; s.Z = cp.z; }
                s.Flags = (byte)(Proto.FlagInWorld | Bridge.CarryFlags() | (SleepSync.Holding ? Proto.FlagSleeping : 0)); s.Seed = Bridge.Seed();
            }
            net.SendState(s);
        }

        void PumpNetwork()
        {
            NetEvent e;
            int guard = 0;
            while (guard++ < 500 && net.Events.TryDequeue(out e))
            {
                switch (e.Type)
                {
                    case NetEventType.Connected:
                        ClearRemotes();
                        foreach (var p in e.Players) remotes[p.Id] = new Remote { Info = p };
                        synced = false;
                        if (net.AdminKey.Length > 0) cfg.SetKey(connectedAddress, net.RoomId, net.AdminKey);
                        SetStatus(L.T("Im Raum \"", "In room \"") + net.RoomName + "\"" + (net.IsAdmin ? L.T(" - du leitest den Raum", " - you own this room") : ""));
                        AddChat(L.T("* Raum ", "* Room ") + net.RoomName + L.T(" auf ", " on ") + net.ServerName + " (" + e.Players.Count + L.T(" Spieler)", " players)"));
                        break;
                    case NetEventType.Disconnected:
                        ClearRemotes();
                        playerProto.Clear();
                        pupInviteFrom = 0; prevPups = new int[0]; PupRole.SetSmall(false); PupRole.ReleaseAll(); pupSimActive = false;
                        if (pupCarriedLock) { Bridge.SetCarriedLock(false); pupCarriedLock = false; }
                        SleepSync.Reset(); WolfRole.Reset(); prevWolf = 0; wolfInviteFrom = 0; awaitMorningUntil = -1f; morningWorldReady = false;
                        history = null; kickMenu = 0; reloadPending = false;
                        worldProgress = -1f; uploadBusy = false; synced = false;
                        SetRole(Role.None);
                        SetStatus(L.T("Getrennt: ", "Disconnected: ") + L.Hub(e.Text));
                        AddChat(L.T("* Getrennt: ", "* Disconnected: ") + L.Hub(e.Text));
                        break;
                    case NetEventType.PlayerJoin:
                        remotes[e.Info.Id] = new Remote { Info = e.Info };
                        AddChat("* " + e.Info.Name + L.T(" ist beigetreten", " joined"));
                        break;
                    case NetEventType.PlayerLeave:
                    {
                        Remote r;
                        if (remotes.TryGetValue(e.Id, out r))
                        {
                            AddChat("* " + r.Info.Name + L.T(" hat verlassen", " left"));
                            if (r.Avatar != null) r.Avatar.Destroy();
                            if (r.Fx != null) r.Fx.Dispose();
                            remotes.Remove(e.Id);
                        }
                        break;
                    }
                    case NetEventType.PlayerState:
                    {
                        Remote r;
                        if (remotes.TryGetValue(e.Id, out r)) { r.Info.State = e.State; r.Info.HasState = true; }
                        break;
                    }
                    case NetEventType.Chat:
                        if (e.Id == 0 && e.Text.StartsWith("wolf_oldversion:")) { AddChat("* " + e.Text.Substring(16) + L.T(" hat eine alte Mod-Version und kann nicht Wolf Mama spielen.", " has an old mod version and cannot play Wolf Mama.")); break; }
                        if (e.Id == 0 && e.Text.StartsWith("pup_declined:")) { AddChat("* " + e.Text.Substring(13) + L.T(" möchte keinen Welpen spielen.", " does not want to play a pup.")); break; }
                        if (e.Id == 0 && e.Text.StartsWith("pup_oldversion:")) { AddChat("* " + e.Text.Substring(15) + L.T(" braucht die Alpha 0.7.2 oder neuer, um einen Welpen zu spielen.", " needs alpha 0.7.2 or newer to play a pup.")); break; }
                        if (e.Id == 0 && e.Text.StartsWith("role_busy:")) { AddChat("* " + e.Text.Substring(10) + L.T(" spielt schon Wolf Mama oder einen Welpen.", " already plays Wolf Mama or a pup.")); break; }
                        if (e.Id == 0 && e.Text.StartsWith("wolf_declined:")) { AddChat("* " + e.Text.Substring(14) + L.T(" möchte nicht Wolf Mama spielen.", " does not want to play Wolf Mama.")); break; }
                        AddChat(e.Id == 0 ? e.Text : NameOf(e.Id) + ": " + e.Text);
                        break;
                    case NetEventType.PupInvite:
                        pupInviteFrom = e.Id; pupInviteName = e.Text; pupInviteAt = Time.unscaledTime;
                        AddChat("* " + e.Text + L.T(" lädt dich ein, einen Welpen zu spielen (F1 = ja, F2 = nein)", " invites you to play a pup (F1 = yes, F2 = no)"));
                        break;
                    case NetEventType.PupState:
                    {
                        var now2 = net.PupPlayers;
                        foreach (int id in now2) if (Array.IndexOf(prevPups, id) < 0) AddChat("* " + (id == net.MyId ? L.T("Du bist jetzt ein Welpe!", "You are a pup now!") : NameOf(id) + L.T(" ist jetzt ein Welpe.", " is a pup now.")));
                        foreach (int id in prevPups) if (Array.IndexOf(now2, id) < 0 && (id == net.MyId || remotes.ContainsKey(id))) AddChat("* " + (id == net.MyId ? L.T("Du bist wieder du selbst.", "You are yourself again.") : NameOf(id) + L.T(" ist kein Welpe mehr.", " is no longer a pup.")));
                        prevPups = now2;
                        break;
                    }
                    case NetEventType.WolfInvite:
                        wolfInviteFrom = e.Id; wolfInviteName = e.Text; wolfInviteAt = Time.unscaledTime;
                        AddChat("* " + e.Text + L.T(" lädt dich ein, Wolf Mama zu spielen (F1 = ja, F2 = nein)", " invites you to play Wolf Mama (F1 = yes, F2 = no)"));
                        break;
                    case NetEventType.WolfState:
                        AddChat(e.Id == 0 ? L.T("* Wolf Mama läuft wieder selbst.", "* Wolf Mama is on her own again.")
                                          : "* " + (e.Id == net.MyId ? L.T("Du spielst", "You are playing") : NameOf(e.Id) + L.T(" spielt", " is playing")) + L.T(" jetzt Wolf Mama.", " Wolf Mama now."));
                        break;
                    case NetEventType.RoomSettings:
                        break;
                    case NetEventType.PlayerProto:
                        playerProto[e.Id] = (int)e.Progress;
                        break;
                    case NetEventType.Lock:
                        if (e.Text == Proto.SimLock)
                            AddChat(e.Id == 0 ? L.T("* Niemand simuliert die Welt gerade", "* Nobody is simulating the world right now") : "* " + NameOf(e.Id) + L.T(" simuliert jetzt die Welt", " is now simulating the world"));
                        break;
                    case NetEventType.Universe:
                        // Nach der gemeinsamen Nacht: den Morgen-Stand des Simulierenden laden
                        if (e.Ok && awaitMorningUntil > Time.unscaledTime && !net.IsSim) { morningWorldReady = true; awaitMorningUntil = -1f; }
                        break;
                    case NetEventType.UploadRequest:
                        // Ohne "frischer Stand" kein Speichern mitten im Spiel (das gäbe einen Ladebildschirm):
                        // Der Hub gibt dann den zuletzt hochgeladenen Stand heraus.
                        // Ausnahme: Sicherung beim Beitritt eines Neuen (zum späteren Zurücksetzen).
                        if (cfg.FreshOnJoin || (e.Id == Proto.UploadJoinSnapshot && cfg.SnapshotOnJoin)) UploadWorld(false); else net.UploadFailed();
                        break;
                    case NetEventType.PlayerFx:
                        if (!e.Ok) break;
                        if (e.Id == net.MyId)
                        {
                            AddChat(L.T("* Die Raum-Leitung entfernt dich ...", "* The room owner is removing you ..."));
                            if (Bridge.IsPlaying()) StartSelfFx();
                        }
                        else
                        {
                            Remote r;
                            if (!remotes.TryGetValue(e.Id, out r)) break;
                            AddChat("* " + r.Info.Name + L.T(" wird entfernt ...", " is being removed ..."));
                            if (r.Info.HasState)
                            {
                                var st = r.Info.State;
                                float eye = st.HeadOffset > 0.3f && st.HeadOffset < 4f ? st.HeadOffset : Avatar.EyeHeight;
                                if (r.Fx != null) r.Fx.Dispose();
                                r.Fx = new PunishShow(new Vector3(st.X, st.Y - eye, st.Z), e.Id, Time.unscaledTime, false);
                            }
                        }
                        break;
                    case NetEventType.History:
                        history = e.History; historyAt = Time.unscaledTime; histScroll = 0; confirmRestore = 0;
                        break;
                    case NetEventType.Reload:
                    {
                        AddChat("* " + e.Text + L.T(" hat die Welt auf Stand ", " reset the world to save ") + e.Id + L.T(" zurückgesetzt. Sie wird neu geladen ...", ". Reloading ..."));
                        bool wasIn = synced || Bridge.IsPlaying();
                        synced = false; SetRole(Role.None); confirmRestore = 0;
                        if (wasIn && selfFx == null) { worldProgress = 0f; worldStatus = L.T("Lade zurückgesetzte Welt ...", "Loading the reset world ..."); reloadPending = true; net.RequestWorld(); }
                        if (net.IsAdmin) net.RequestHistory();
                        break;
                    }
                    case NetEventType.Edit:
                        if (e.Data != null && e.Data.Length > 4 && (e.Data[0] == WorldEditSync.EditPropRemove || e.Data[0] == WorldEditSync.EditHeight))
                        {
                            // Landschaft: unabhängig vom Bau-Abgleich, gilt für alle Rollen
                            if (role != Role.None)
                                try { WorldEditSync.Apply(e.Data[0], new BinaryReader(new MemoryStream(e.Data, 1, e.Data.Length - 1))); }
                                catch (Exception ex) { LogErr("Landschaft übernehmen: " + ex.Message); }
                        }
                        else if (e.Data != null && e.Data.Length >= 4 && e.Data[0] == EditEmote) { try { ApplyEmoteEdit(e.Id, e.Data); } catch (Exception ex) { LogErr("Ruf: " + ex.Message); } }
                        else if (e.Data != null && e.Data.Length >= 2 && e.Data[0] == PupRole.EditPupLinks)
                        {
                            try { PupRole.ApplyEdit(new BinaryReader(new MemoryStream(e.Data, 1, e.Data.Length - 1)), e.Id == net.SimOwner, net.IsSim); }
                            catch (Exception ex) { LogErr("Welpen-Zuordnung: " + ex.Message); }
                        }
                        else BuildSync.Apply(e.Data, e.Id == net.SimOwner, RoleNumber(), Time.unscaledTime);
                        break;
                    case NetEventType.Entities:
                        if (role == Role.Mirror && e.Id == net.SimOwner) Sync.Apply(e.Data, Time.unscaledTime);
                        break;
                    case NetEventType.WorldProgress:
                        worldProgress = e.Progress;
                        worldStatus = L.T("Welt wird empfangen: ", "Receiving world: ") + (int)(e.Progress * 100f) + " %";
                        break;
                    case NetEventType.WorldDone:
                        worldProgress = -1f;
                        if (!e.Ok) { worldStatus = L.T("Auf dem Server liegt noch keine Welt.", "There is no world on the server yet."); break; }
                        ClientLoadWorld(e.Data);
                        break;
                }
            }
        }

        void ClearRemotes()
        {
            foreach (var r in remotes.Values) { if (r.Avatar != null) r.Avatar.Destroy(); if (r.Fx != null) r.Fx.Dispose(); }
            remotes.Clear();
        }

        // ------------------------------------------------------------ Weltübertragung

        /// Speichert die laufende Welt und lädt sie auf den Server. manual = vom Spieler ausgelöst.
        void UploadWorld(bool manual)
        {
            bool allowed = net.Connected && (net.SimOwner == 0 || net.IsSim);
            string folder = allowed && !uploadBusy && Bridge.IsPlaying() ? Bridge.SessionsFolder() : null;
            if (folder == null)
            {
                if (!manual) net.UploadFailed();
                else SetStatus(L.T("Hochladen geht nur im Spiel und wenn kein anderer die Welt simuliert.", "You can only upload while in game and when nobody else is simulating."));
                return;
            }
            uploadBusy = true;
            if (manual) worldStatus = L.T("Welt wird gespeichert ...", "Saving world ...");
            bool started = Bridge.SaveWorld(SyncSaveName, ok =>
            {
                if (!ok) { uploadBusy = false; net.UploadFailed(); if (manual) worldStatus = L.T("Speichern fehlgeschlagen.", "Saving failed."); return; }
                string path = Path.Combine(folder, SyncSaveName + ".family");
                string info = "seed=" + Bridge.Seed();
                if (manual) worldStatus = L.T("Welt wird hochgeladen ...", "Uploading world ...");
                var t = new Thread(() =>
                {
                    bool sent = false;
                    try
                    {
                        byte[] data = File.ReadAllBytes(path);
                        sent = net.UploadWorld(data, info);
                        Log.Write("Welt hochgeladen: " + data.Length + " Bytes");
                    }
                    catch (Exception ex) { Log.Write("Hochladen fehlgeschlagen: " + ex.Message); net.UploadFailed(); }
                    if (sent) synced = true;
                    if (manual) worldStatus = sent ? L.T("Welt liegt jetzt auf dem Server.", "The world is now on the server.") : L.T("Hochladen fehlgeschlagen.", "Upload failed.");
                    uploadBusy = false;
                });
                t.IsBackground = true; t.Start();
            });
            if (!started) { uploadBusy = false; net.UploadFailed(); if (manual) worldStatus = L.T("Das Spiel speichert gerade - bitte gleich nochmal.", "The game is saving right now - please try again in a moment."); }
        }

        readonly Dictionary<string, int> errCounts = new Dictionary<string, int>();
        float notReadySince = -1f;

        /// Fehler protokollieren: die ersten 3 jeder Art, danach jeden 200. (damit wiederkehrende Fehler sichtbar bleiben).
        void LogErr(string msg)
        {
            string key = msg.Length > 40 ? msg.Substring(0, 40) : msg;
            int n; errCounts.TryGetValue(key, out n); errCounts[key] = ++n;
            if (n <= 3 || n % 200 == 0) Log.Write("Fehler (" + n + "x): " + msg);
        }

        int RoleNumber() { return role == Role.Simulator ? 1 : role == Role.Mirror ? 2 : 0; }

        /// Nach dem Schlafen: das Autosave des Spiels hochladen. Dabei gibt es keinen zusätzlichen Ladebildschirm.
        void TickNightUpload(float now, bool playing)
        {
            bool sl = Bridge.IsSleeping();
            if (sl && !wasSleeping) sleepStarted = DateTime.Now;
            if (!sl && wasSleeping) nightCheckAt = now + 5f;
            wasSleeping = sl;
            if (nightCheckAt < 0f || now < nightCheckAt) return;
            nightCheckAt = -1f;
            if (!net.IsSim || !synced || uploadBusy) return;
            string folder = Bridge.SessionsFolder();
            if (folder == null || !Directory.Exists(folder)) return;
            string best = null; DateTime bestTime = sleepStarted.AddSeconds(-2);
            foreach (string f in Directory.GetFiles(folder, "*.family"))
            {
                string n = Path.GetFileName(f);
                if (n.StartsWith("online_")) continue;
                DateTime t = File.GetLastWriteTime(f);
                if (t > bestTime) { bestTime = t; best = f; }
            }
            if (best == null) { Log.Write("Nach dem Schlafen kein neues Autosave gefunden."); return; }
            uploadBusy = true;
            string path = best, info = "seed=" + Bridge.Seed();
            var th = new Thread(() =>
            {
                try
                {
                    byte[] data = File.ReadAllBytes(path);
                    if (net.UploadWorld(data, info)) Log.Write("Autosave nach dem Schlafen hochgeladen: " + Path.GetFileName(path) + " (" + data.Length + " Bytes)");
                }
                catch (Exception ex) { Log.Write("Autosave hochladen fehlgeschlagen: " + ex.Message); }
                uploadBusy = false;
            });
            th.IsBackground = true; th.Start();
        }

        void SetRole(Role r)
        {
            if (role == r) return;
            Role old = role; role = r;
            BuildSync.Reset();
            try
            {
                if (r == Role.Mirror) { Sync.BecomeMirror(); RigidSync.Clear(); }
                else if (old == Role.Mirror) { Sync.BecomeSimulator(); RigidSync.BecomeSimulator(); } // auch beim Trennen: Welt läuft allein weiter
                else RigidSync.Clear();
            }
            catch (Exception e) { Log.Write("Rollenwechsel: " + e); }
            nextFull = 0;
        }

        /// Entscheidet, ob dieser Spieler simuliert oder spiegelt, und sendet bzw. empfängt Welpen-Positionen.
        void TickSync(float now, bool playing, int seed)
        {
            if (!net.Connected) { SetRole(Role.None); return; }
            bool ready = synced && playing;
            int owner = net.SimOwner;

            // Kurz schlafen oder im Menü: Simulation 45 s behalten, statt sie sofort abzugeben (sonst wechselt sie ständig hin und her)
            if (net.IsSim && !ready)
            {
                if (notReadySince < 0f) notReadySince = now;
                SetRole(Role.None);
                if (now - notReadySince > 45f || !synced) { net.SendLock(Proto.SimLock, Proto.LockRelease); notReadySince = -1f; }
                return;
            }
            notReadySince = -1f;
            if (ready && owner == 0 && now >= nextLockTry) { nextLockTry = now + 2f; net.SendLock(Proto.SimLock, Proto.LockAcquire); }

            if (ready && net.IsSim) SetRole(Role.Simulator);
            else if (ready && owner != 0)
            {
                // Spiegeln nur, wenn der simulierende Spieler in derselben Welt ist
                Remote sim;
                bool sameWorld = remotes.TryGetValue(owner, out sim) && sim.Info.HasState && (sim.Info.State.Flags & Proto.FlagInWorld) != 0 && sim.Info.State.Seed == seed;
                SetRole(sameWorld ? Role.Mirror : Role.None);
            }
            else SetRole(Role.None);

            TickNightUpload(now, playing);
            if (remotes.Count >= 2) BuildSync.Tick(RoleNumber(), now, net.SendEdit);
            if (role == Role.Mirror)
            {
                try { Sync.Tick(now); Sync.TickWolf(now); RigidSync.Tick(now); }
                catch (Exception e) { LogErr("Glättung: " + e.Message); }
            }
            try
            {
                WorldEditSync.Tick(now, role != Role.None && remotes.Count >= 2, net.SendEdit);
                RigidSync.SetMirroring(role == Role.Mirror);
                if (role == Role.Mirror) { RigidSync.HookSpawns(now); RigidSync.SendLocalSpawns(now, net.SendEdit); RigidSync.SendLocalDeletes(now, net.SendEdit); }
            }
            catch (Exception e) { LogErr("Landschaft/Entstehen: " + e.Message); }
            if (role == Role.Mirror && remotes.Count >= 2 && now >= nextHold) { nextHold = now + 0.1f; try { RigidSync.TickHolder(net.SendEdit); Sync.TickHolder(net.SendEdit); } catch (Exception e) { LogErr("Halten: " + e.Message); } }
            // Interessensbereich: Positionen der Mitspieler in dieser Welt bzw. die eigene
            Sync.Centers.Clear();
            foreach (var rm in remotes.Values)
                if (rm.Info.Id != net.MyId && rm.Info.HasState && (rm.Info.State.Flags & Proto.FlagInWorld) != 0 && rm.Info.State.Seed == seed)
                    Sync.Centers.Add(new Vector3(rm.Info.State.X, rm.Info.State.Y, rm.Info.State.Z));
            try { Camera c = Camera.main; Sync.HasMyPos = c != null; if (c != null) Sync.MyPos = c.transform.position; } catch { Sync.HasMyPos = false; }
            if (role != Role.Simulator || remotes.Count < 2 || Sync.Centers.Count == 0) return;
            if (now >= nextFull)
            {
                nextFull = now + 3f; nextDelta = now + 0.1f;
                Sync.Capture(true, net.SendEntities);
                try { RigidSync.Capture(true, net.SendEntities); } catch (Exception e) { LogErr("Physik senden: " + e.Message); }
            }
            else if (now >= nextDelta)
            {
                nextDelta = now + 0.1f;
                Sync.Capture(false, net.SendEntities);
                try { Sync.CaptureWolf(net.SendEntities); } catch (Exception e) { LogErr("Wolfsmama senden: " + e.Message); }
                try { RigidSync.Capture(false, net.SendEntities); } catch (Exception e) { LogErr("Physik senden: " + e.Message); }
            }
        }

        void ClientLoadWorld(byte[] data)
        {
            try
            {
                string folder = Bridge.SessionsFolder();
                if (folder == null) { worldStatus = L.T("Speicherordner des Spiels nicht gefunden.", "Game save folder not found."); return; }
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, JoinSaveName + ".family");
                using (var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                    f.Write(data, 0, data.Length);
                Log.Write("Welt empfangen: " + data.Length + " Bytes -> " + path);
                Bridge.ForgetTestPups();
                SetRole(Role.None);
                Sync.WorldChanged(); PupRole.WorldChanged(); Bridge.ForgetPupTemplate(); pupSimActive = false;
                BuildSync.Reset();
                WorldEditSync.Reset();
                if (Bridge.LoadWorld(JoinSaveName))
                {
                    synced = true;
                    worldStatus = L.T("Welt geladen.", "World loaded.");
                    SetOpen(false);
                }
                else worldStatus = L.T("Welt gespeichert als \"", "World saved as \"") + JoinSaveName + L.T("\". Bitte im Spielmenü unter Laden öffnen.", "\". Please open it via Load in the game menu.");
            }
            catch (Exception e) { worldStatus = "Fehler beim Laden: " + e.Message; Log.Write(worldStatus); }
        }

        // ------------------------------------------------------------ Serverliste

        void RefreshAll()
        {
            nextRefresh = Time.unscaledTime + 10f;
            foreach (var row in rows) Refresh(row);
        }

        void Refresh(HubRow row)
        {
            if (row.Querying) return;
            row.Querying = true;
            var t = new Thread(() =>
            {
                HubStatus st;
                try { st = NetClient.QueryRooms(row.Address); } catch (Exception e) { st = new HubStatus { Error = e.Message }; }
                row.Status = st;
                row.Querying = false;
            });
            t.IsBackground = true; t.Start();
        }

        void SaveServers()
        {
            cfg.Servers.Clear();
            foreach (var r in rows) if (!r.FromHubFile) cfg.Servers.Add(new SavedServer { Address = r.Address });
            cfg.Save();
        }

        void PrepareConnect(string address)
        {
            cfg.PlayerName = Proto.CleanName(cfg.PlayerName);
            cfg.Save();
            connectedAddress = address;
            worldStatus = "";
        }

        void JoinRoom(HubRow hub, RoomInfo room)
        {
            PrepareConnect(hub.Address);
            net.Join(hub.Address, cfg.PlayerName, buildId, room.Id, passwordInput, cfg.GetKey(hub.Address, room.Id));
            SetStatus(L.T("Trete \"", "Joining \"") + room.Name + L.T("\" bei ...", "\" ..."));
        }

        void CreateRoom(HubRow hub)
        {
            string roomName = Proto.CleanText(roomNameInput, Proto.MaxRoomNameLength);
            if (roomName.Length < 2) { SetStatus(L.T("Gib einen Raumnamen mit mindestens 2 Zeichen ein.", "Enter a room name with at least 2 characters.")); return; }
            PrepareConnect(hub.Address);
            net.Create(hub.Address, cfg.PlayerName, buildId, roomName, passwordInput);
            SetStatus(L.T("Erstelle Raum \"", "Creating room \"") + roomName + "\" ...");
        }

        void StartLocalServer()
        {
            try
            {
                string exe = Path.Combine(Log.ModFolder, "FamilyTimeServer.exe");
                if (!File.Exists(exe)) { SetStatus(L.T("FamilyTimeServer.exe fehlt im Mod-Ordner.", "FamilyTimeServer.exe is missing from the mod folder.")); return; }
                var psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.UseShellExecute = true;
                Process.Start(psi);
                HubRow local = null;
                foreach (var r in rows) if (r.Address.StartsWith("127.0.0.1")) local = r;
                if (local == null) { local = new HubRow { Address = "127.0.0.1" }; rows.Insert(0, local); SaveServers(); }
                selectedHub = local;
                nextRefresh = Time.unscaledTime + 1.5f;
                SetStatus(L.T("Server gestartet. Gib einen Raumnamen ein und klicke \"Raum erstellen\".", "Server started. Enter a room name and click \"Create room\"."));
            }
            catch (Exception e) { SetStatus(L.T("Server konnte nicht gestartet werden - bitte start_server.bat doppelklicken. (", "Could not start the server - please double-click start_server.bat. (") + e.Message + ")"); }
        }

        // ------------------------------------------------------------ Welpen-Test

        void TickTest(float dt, bool playing)
        {
            if ((spawnQueue > 0 || benchStep >= 0) && !playing) { spawnQueue = 0; benchStep = -1; testStatus = L.T("Abgebrochen (nicht im Spiel).", "Cancelled (not in game)."); return; }

            if (spawnQueue > 0)
            {
                Camera cam = Camera.main;
                if (cam == null) { spawnQueue = 0; return; }
                int batch = Mathf.Min(spawnQueue, 250), made;
                Vector3 c = cam.transform.position; c.y -= Bridge.HeadOffset();
                string err = Bridge.SpawnPups(batch, c, out made);
                spawnQueue -= batch;
                if (err != null) { spawnQueue = 0; testStatus = err; if (benchStep >= 0) FinishBench(L.T("Abbruch: ", "Stopped: ") + err); }
                else if (benchStep < 0) testStatus = Bridge.TestPupCount + L.T(" Test-Welpen erzeugt", " test pups spawned") + (spawnQueue > 0 ? " (" + spawnQueue + L.T(" folgen)", " to go)") : "");
                return;
            }

            if (benchStep < 0) return;
            benchTimer += dt;
            if (benchPhase == 0)
            {
                int target = BenchTargets[benchStep];
                int missing = target - Bridge.TestPupCount;
                if (missing > 0) { spawnQueue = missing; testStatus = L.T("Benchmark: erzeuge bis ", "Benchmark: spawning up to ") + target + L.T(" Welpen ...", " pups ..."); return; }
                benchPhase = 1; benchTimer = 0;
            }
            else if (benchPhase == 1)
            {
                testStatus = L.T("Benchmark: ", "Benchmark: ") + Bridge.TestPupCount + L.T(" Welpen, warte kurz ...", " pups, waiting a moment ...");
                if (benchTimer >= 4f) { benchPhase = 2; benchTimer = 0; benchFrames = 0; benchWorst = 0; }
            }
            else
            {
                benchFrames++; if (dt > benchWorst) benchWorst = dt;
                testStatus = L.T("Benchmark: ", "Benchmark: ") + Bridge.TestPupCount + L.T(" Welpen, messe ...", " pups, measuring ...");
                if (benchTimer >= 5f)
                {
                    float avg = benchFrames / benchTimer;
                    string line = Bridge.TestPupCount + ";" + Bridge.InstanceCount() + ";" + avg.ToString("0.0") + ";" + (benchWorst * 1000f).ToString("0.0");
                    benchLines.Add(line);
                    Log.Write("Benchmark: " + Bridge.TestPupCount + " Welpen -> " + avg.ToString("0.0") + " FPS, längster Frame " + (benchWorst * 1000f).ToString("0") + " ms");
                    benchStep++; benchPhase = 0; benchTimer = 0;
                    if (avg < 8f) FinishBench(L.T("Abbruch unter 8 FPS bei ", "Stopped below 8 FPS at ") + Bridge.TestPupCount + L.T(" Welpen", " pups"));
                    else if (benchStep >= BenchTargets.Length) FinishBench(L.T("Fertig", "Done"));
                }
            }
        }

        void FinishBench(string result)
        {
            benchStep = -1; spawnQueue = 0;
            string path = Path.Combine(Log.ModFolder, "benchmark.csv");
            try
            {
                var sb = new System.Text.StringBuilder(L.T("Test-Welpen;Instanzen gesamt;FPS Durchschnitt;laengster Frame ms\r\n", "Test pups;Instances total;FPS average;longest frame ms\r\n"));
                foreach (string l in benchLines) sb.Append(l).Append("\r\n");
                File.WriteAllText(path, sb.ToString());
            }
            catch (Exception e) { Log.Write("benchmark.csv: " + e.Message); }
            testStatus = result + L.T(". Ergebnis in benchmark.csv im Mod-Ordner.", ". Results in benchmark.csv in the mod folder.");
            Log.Write("Benchmark beendet: " + result);
        }

        // ------------------------------------------------------------ Fenster

        void SetOpen(bool value)
        {
            if (open == value) return;
            open = value;
            Ui.Focus = 0; confirmLoad = false; confirmUpload = false; confirmTake = false; confirmTest = false; confirmDelete = false;
            Bridge.SetUiMode(open || emoteOpen);
            try
            {
                if (open)
                {
                    nextRefresh = 0;
                    if (cfg.BlockGameMenu)
                    {
                        // Eingabemodul des Spielmenüs pausieren, damit Klicks im Mod-Fenster nicht auch das Spielmenü treffen
                        var es = UnityEngine.EventSystems.EventSystem.current;
                        var module = es != null ? es.GetComponent<UnityEngine.EventSystems.BaseInputModule>() : null;
                        if (module != null && module.enabled) { module.enabled = false; blockedModule = module; }
                    }
                }
                else
                {
                    cfg.Save();
                    if (blockedModule != null) { blockedModule.enabled = true; blockedModule = null; }
                }
            }
            catch (Exception e) { Log.Write("Menü-Sperre: " + e.Message); }
        }

        void OnGUI()
        {
            Event ev = Event.current;
            if (ev == null) return;
            if (ev.type == EventType.KeyDown && ev.keyCode == toggleKey) { SetOpen(!open); ev.Use(); return; }
            if (!open && HandleEmoteKeys(ev)) return;
            if (ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.F1 || ev.keyCode == KeyCode.F2))
            {
                bool yes = ev.keyCode == KeyCode.F1;
                if (wolfInviteFrom != 0) { net.WolfAnswer(yes); wolfInviteFrom = 0; ev.Use(); return; }
                if (pupInviteFrom != 0) { net.PupAnswer(yes); pupInviteFrom = 0; ev.Use(); return; }
                if (!yes && SleepSync.Holding) { SleepSync.WakeUp(); ev.Use(); return; }
            }

            float scale = Mathf.Clamp(Screen.height / 900f, 1f, 2.5f);
            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float sw = Screen.width / scale, sh = Screen.height / scale;
            try
            {
                Ui.Begin();
                DrawOverlay(sw, sh, scale);
                if (open) DrawWindow(sw, sh);
                Ui.End();
            }
            catch (Exception e) { Log.Write("Fensterfehler: " + e); }
            GUI.matrix = oldMatrix;
        }

        void DrawOverlay(float sw, float sh, float scale)
        {
            float now = Time.unscaledTime;
            DrawStormTint(sw, sh);
            DrawSelfFx(sw, sh, now);
            DrawPrompts(sw, sh, now);
            DrawEmotePanel(sw, sh);
            if (!open)
            {
                if (!hintShown && now - startTime < 20f)
                    Ui.Shadowed(new Rect(10, 8, 600, 22), L.T("Family Time Online geladen - ", "Family Time Online loaded - ") + toggleKey + L.T(" öffnet das Online-Fenster", " opens the online window"), new Color(1f, 0.95f, 0.6f), TextAnchor.UpperLeft);
                else if (net.Connected)
                    Ui.Shadowed(new Rect(10, 8, 600, 22), L.T("Online: ", "Online: ") + remotes.Count + L.T(" Spieler  (", " players  (") + toggleKey + ")", new Color(0.7f, 1f, 0.7f), TextAnchor.UpperLeft);
                // letzte Chatzeilen kurz einblenden
                if (now - lastChatTime < 8f)
                {
                    int n = Mathf.Min(4, chat.Count);
                    for (int i = 0; i < n; i++)
                        Ui.Shadowed(new Rect(10, sh - 150 + i * 20, sw * 0.6f, 22), chat[chat.Count - n + i], Color.white, TextAnchor.UpperLeft);
                }
            }
            else hintShown = true;

            // Namensschilder über den anderen Spielern
            Camera cam = null;
            try { cam = Camera.main; } catch { }
            if (cam == null || Event.current.type != EventType.Repaint) return;
            Matrix4x4 vp = cam.projectionMatrix * cam.worldToCameraMatrix;
            Vector3 camPos = cam.transform.position;
            foreach (var r in remotes.Values)
            {
                if (r.Info.Id == net.MyId) continue;
                Vector3 world;
                Vector3 wolfPos, wolfFwd;
                if (r.Info.Id == net.WolfPlayer && !r.Show && WolfRole.TryGetPosition(out wolfPos, out wolfFwd)) world = wolfPos + new Vector3(0, 1.9f, 0);
                else if (net.IsPupPlayer(r.Info.Id) && r.Fx == null && r.Info.HasState && (r.Info.State.Flags & Proto.FlagInWorld) != 0)
                {
                    var ps = r.Info.State; float he = ps.HeadOffset > 0.2f && ps.HeadOffset < 4f ? ps.HeadOffset : PupRole.EyeHeight;
                    world = new Vector3(ps.X, ps.Y - he + 1.05f, ps.Z);
                }
                else if (!r.Show) continue;
                else if (r.Avatar != null && r.Avatar.Root != null && r.Avatar.Root.activeSelf) world = r.Avatar.HeadTop;
                else world = new Vector3(r.Info.State.X, r.Info.State.Y + 0.35f, r.Info.State.Z); // Figur nicht darstellbar: wenigstens das Namensschild
                Vector4 clip = vp * new Vector4(world.x, world.y, world.z, 1f);
                if (clip.w <= 0.05f) continue;
                float nx = clip.x / clip.w, ny = clip.y / clip.w;
                if (nx < -1.1f || nx > 1.1f || ny < -1.1f || ny > 1.1f) continue;
                float x = (nx * 0.5f + 0.5f) * sw, y = (1f - (ny * 0.5f + 0.5f)) * sh;
                float dist = (world - camPos).magnitude;
                string text = r.Info.Name + (dist > 15f ? "  " + (int)dist + " m" : "");
                if (r.Fx != null && r.Fx.Cycle > 0) text = r.Info.Name + "  [" + r.Fx.Cycle + "/" + Proto.PunishCycles + "]";
                Ui.Shadowed(new Rect(x - 150, y - 24, 300, 22), text, r.Info.Id == net.SimOwner ? new Color(1f, 0.9f, 0.5f) : Color.white, TextAnchor.MiddleCenter);
            }
        }

        /// Einladung zu Wolf Mama (F1/F2) und Warten im Bett.
        void DrawPrompts(float sw, float sh, float now)
        {
            string text = null;
            if (wolfInviteFrom != 0)
                text = wolfInviteName + L.T(" lädt dich ein, Wolf Mama zu spielen.", " invites you to play Wolf Mama.") + "\n"
                     + L.T("Du stehst dann dort, wo sie gerade ist. Du kannst weiter alles machen, die anderen sehen dich als Wolf Mama.", "You will be placed where she is. You can still do everything; the others see you as Wolf Mama.") + "\n"
                     + L.T("F1 = Ja      F2 = Nein", "F1 = Yes      F2 = No") + "   (" + Mathf.Max(0, (int)(60f - (now - wolfInviteAt))) + " s)";
            else if (pupInviteFrom != 0)
                text = pupInviteName + L.T(" lädt dich ein, einen Welpen zu spielen.", " invites you to play a pup.") + "\n"
                     + L.T("Du wirst klein, die anderen sehen dich als Welpen und können dich hochheben und tragen.", "You become small; the others see you as a pup and can pick you up and carry you.") + "\n"
                     + L.T("F1 = Ja      F2 = Nein", "F1 = Yes      F2 = No") + "   (" + Mathf.Max(0, (int)(60f - (now - pupInviteAt))) + " s)";
            else if (pupCarriedLock)
                text = L.T("Du wirst getragen. Sobald du abgesetzt wirst, kannst du wieder laufen.", "You are being carried. Once you are put down you can walk again.");
            else if (SleepSync.Holding)
            {
                var awake = new List<string>();
                int seed = Bridge.Seed(), total = 1, asleep = 1;
                foreach (var r in OthersInWorld(seed)) { total++; if ((r.Info.State.Flags & Proto.FlagSleeping) != 0) asleep++; else awake.Add(r.Info.Name); }
                text = L.T("Du schläfst. Die Nacht beginnt, wenn alle im Bett sind (", "You are asleep. The night starts when everyone is in bed (") + asleep + "/" + total + ").\n"
                     + (awake.Count > 0 ? L.T("Noch wach: ", "Still awake: ") + string.Join(", ", awake.ToArray()) + "\n" : "")
                     + L.T("F2 = aufstehen", "F2 = get up");
            }
            if (text == null) return;
            Rect r0 = new Rect(sw * 0.5f - 300f, sh * 0.2f, 600f, 74f);
            Ui.Panel(r0, new Color(0.08f, 0.08f, 0.12f, 1f));
            Ui.Label(new Rect(r0.x + 14, r0.y + 8, r0.width - 28, r0.height - 12), text, new Color(1f, 0.92f, 0.7f));
        }

        /// Gewitter verdunkelt den Bildschirm, Blitze hellen ihn kurz auf - beim Entfernten und bei allen in der Nähe.
        void DrawStormTint(float sw, float sh)
        {
            float dark = 0f, flash = 0f;
            if (selfFx != null) { dark = selfFx.Ending ? 0f : 0.35f; flash = selfFx.LightningFlash * 0.55f; }
            else
            {
                Camera cam = null; try { cam = Camera.main; } catch { }
                if (cam == null) return;
                foreach (var r in remotes.Values)
                {
                    if (r.Fx == null || !r.Show) continue;
                    float near = Mathf.Clamp01(1f - (r.Fx.Ground - cam.transform.position).magnitude / 70f);
                    dark = Mathf.Max(dark, (r.Fx.Ending ? 0f : 0.25f) * near);
                    flash = Mathf.Max(flash, r.Fx.LightningFlash * 0.4f * near);
                }
            }
            if (dark > 0.01f) Ui.Fill(new Rect(0, 0, sw, sh), new Color(0.03f, 0.04f, 0.1f, dark));
            if (flash > 0.01f) Ui.Fill(new Rect(0, 0, sw, sh), new Color(0.9f, 0.93f, 1f, flash));
        }

        /// Bildschirm des Entfernten: Ladezähler, Aufblitzen bei jedem Zurücksetzen, Störstreifen.
        void DrawSelfFx(float sw, float sh, float now)
        {
            if (selfFx == null)
            {
                if (selfFxEnd > 0f && !net.Connected)
                {
                    float a = Mathf.Clamp01(1f - (now - selfFxEnd - 2.5f) / 1.5f);
                    Ui.Fill(new Rect(0, 0, sw, sh), new Color(0, 0, 0, a));
                    Ui.Big(new Rect(0, sh * 0.45f, sw, 40), L.T("Verbindung getrennt.", "Connection closed."), new Color(1f, 1f, 1f, a), 26);
                }
                return;
            }
            int n = selfFx.Cycle;
            if (selfFx.Ending) Ui.Fill(new Rect(0, 0, sw, sh), new Color(0, 0, 0, Mathf.Clamp01(1f - selfFx.Scale)));
            if (selfFx.Flash > 0f) Ui.Fill(new Rect(0, 0, sw, sh), new Color(1f, 0.05f, 0.1f, selfFx.Flash * 0.55f));
            // Störstreifen, mehr je öfter geladen wurde
            int bars = n / 3;
            int frame = (int)(now * 24f);
            for (int i = 0; i < bars; i++)
            {
                uint h = (uint)(frame * 7919 + i * 104729); h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
                float y = (h % 1000) / 1000f * sh, hgt = 2f + (h >> 10) % 18;
                float x = ((h >> 4) % 200) - 100f;
                Color c = (h & 1) == 0 ? new Color(1f, 0.15f, 0.2f, 0.35f) : new Color(0.1f, 0.9f, 1f, 0.25f);
                Ui.Fill(new Rect(x, y, sw, hgt), c);
            }
            if (n <= 0) return;
            float shake = n > 20 ? (Mathf.Sin(now * 50f) * (n - 20) * 0.4f) : 0f;
            string title = L.T("DATEI 3 WIRD GELADEN", "LOADING FILE 3");
            Rect tr = new Rect(shake, sh * 0.12f, sw, 50);
            Ui.Big(new Rect(tr.x - 3, tr.y, tr.width, tr.height), title, new Color(0.1f, 0.9f, 1f, 0.5f), 34);
            Ui.Big(new Rect(tr.x + 3, tr.y, tr.width, tr.height), title, new Color(1f, 0.1f, 0.2f, 0.5f), 34);
            Ui.Big(tr, title, Color.white, 34);
            Ui.Big(new Rect(0, sh * 0.12f + 48, sw, 40), n + " / " + Proto.PunishCycles, n >= 30 ? new Color(1f, 0.3f, 0.3f) : new Color(1f, 0.95f, 0.7f), 28);
        }

        void DrawWindow(float sw, float sh)
        {
            const float W = 560, H = 520;
            Rect win = new Rect((sw - W) / 2f, (sh - H) / 2f, W, H);
            Ui.Panel(win, new Color(0.08f, 0.08f, 0.1f, 1f));
            Ui.Label(new Rect(win.x + 14, win.y + 8, 300, 22), "Family Time Online", new Color(1f, 0.92f, 0.6f));
            if (Ui.Button(new Rect(win.xMax - 34, win.y + 8, 24, 22), "X")) { SetOpen(false); return; }
            if (Ui.Button(new Rect(win.xMax - 120, win.y + 8, 80, 22), L.En ? "Deutsch" : "English"))
            { L.En = !L.En; cfg.Language = L.En ? "en" : "de"; cfg.Save(); }

            string[] tabs = { "Server", L.T("Spieler & Chat", "Players & Chat"), L.T("Welpen-Test", "Pup test"), L.T("Zurücksetzen", "Rollback") };
            float tw = (W - 24 - (tabs.Length - 1) * 6) / tabs.Length;
            for (int i = 0; i < tabs.Length; i++)
                if (Ui.Button(new Rect(win.x + 12 + i * (tw + 6), win.y + 38, tw, 26), tabs[i], true, tab == i))
                {
                    tab = i; Ui.Focus = 0; confirmLoad = false; confirmUpload = false; confirmTake = false; confirmTest = false; confirmRestore = 0;
                    if (i == 3 && net.Connected && net.IsAdmin) net.RequestHistory();
                }

            Rect body = new Rect(win.x + 12, win.y + 74, W - 24, H - 110);
            if (tab == 0) DrawServers(body);
            else if (tab == 1) DrawPlayers(body);
            else if (tab == 2) DrawTest(body);
            else DrawRollback(body);

            if (Time.unscaledTime < statusUntil)
                Ui.Label(new Rect(win.x + 14, win.yMax - 30, W - 28, 22), status, new Color(0.8f, 0.9f, 1f));
        }

        void DrawServers(Rect b)
        {
            float y = b.y;
            Ui.Label(new Rect(b.x, y + 3, 90, 22), L.T("Dein Name:", "Your name:"));
            string name = Ui.TextField(new Rect(b.x + 90, y, 200, 24), cfg.PlayerName, 1, Proto.MaxNameLength);
            if (name != cfg.PlayerName) { cfg.PlayerName = name; }
            Ui.Label(new Rect(b.x + 300, y + 3, 70, 22), L.T("Passwort:", "Password:"));
            passwordInput = Ui.TextField(new Rect(b.x + 370, y, 166, 24), passwordInput, 2, 32, true);
            y += 32;

            if (net.Connected || net.Connecting)
            {
                string line = net.Connecting ? L.T("Verbinde mit ", "Connecting to ") + connectedAddress + " ..." :
                    L.T("Raum: ", "Room: ") + net.RoomName + "  (" + net.ServerName + ")" + (net.PingMs >= 0 ? "  " + net.PingMs + " ms" : "") + (net.IsAdmin ? L.T("  - du leitest", "  - you own it") : "");
                Ui.Label(new Rect(b.x, y + 3, 330, 22), line, new Color(0.7f, 1f, 0.7f));
                if (net.Connected && net.IsAdmin)
                {
                    if (!confirmDelete) { if (Ui.Button(new Rect(b.x + 336, y, 100, 24), L.T("Raum löschen", "Delete room"))) confirmDelete = true; }
                    else if (Ui.Button(new Rect(b.x + 336, y, 100, 24), L.T("Wirklich?", "Sure?"), true, true)) { confirmDelete = false; net.DeleteRoom(); }
                }
                if (Ui.Button(new Rect(b.x + 442, y, 94, 24), L.T("Verlassen", "Leave"))) { net.Disconnect(L.T("Du hast den Raum verlassen", "You left the room")); }
                y += 28;
                if (net.Connected)
                {
                    bool playingNow = Bridge.IsPlaying();
                    bool canUpload = playingNow && !uploadBusy && (net.SimOwner == 0 || net.IsSim);
                    if (confirmLoad)
                    {
                        Ui.Label(new Rect(b.x, y + 3, 300, 22), L.T("Dein ungespeicherter Stand geht verloren.", "Your unsaved progress will be lost."), new Color(1f, 0.8f, 0.5f));
                        if (Ui.Button(new Rect(b.x + 306, y, 110, 24), L.T("Ja, laden", "Yes, load"), true, true)) { confirmLoad = false; worldProgress = 0f; worldStatus = L.T("Warte auf den Server ...", "Waiting for the server ..."); net.RequestWorld(); }
                        if (Ui.Button(new Rect(b.x + 422, y, 110, 24), L.T("Abbrechen", "Cancel"))) confirmLoad = false;
                    }
                    else if (confirmUpload)
                    {
                        Ui.Label(new Rect(b.x, y + 3, 300, 22), L.T("Die Welt auf dem Server wird ersetzt.", "The world on the server will be replaced."), new Color(1f, 0.8f, 0.5f));
                        if (Ui.Button(new Rect(b.x + 306, y, 110, 24), L.T("Ja, hochladen", "Yes, upload"), true, true)) { confirmUpload = false; UploadWorld(true); }
                        if (Ui.Button(new Rect(b.x + 422, y, 110, 24), L.T("Abbrechen", "Cancel"))) confirmUpload = false;
                    }
                    else
                    {
                        bool canLoad = net.UniverseExists && worldProgress < 0f;
                        if (Ui.Button(new Rect(b.x, y, 178, 24), L.T("Welt vom Server laden", "Load world from server"), canLoad, canLoad && !synced)) confirmLoad = true;
                        if (Ui.Button(new Rect(b.x + 184, y, 178, 24), L.T("Meine Welt hochladen", "Upload my world"), canUpload, canUpload && !net.UniverseExists))
                        { if (net.UniverseExists) confirmUpload = true; else UploadWorld(true); }
                        Ui.Label(new Rect(b.x + 370, y + 3, 170, 22), net.UniverseExists ? L.T("Server-Welt: Stand ", "Server world: version ") + net.UniverseVersion : L.T("Server hat noch keine Welt", "Server has no world yet"), Color.gray);
                    }
                    y += 28;
                    if (worldStatus.Length > 0) { Ui.Label(new Rect(b.x, y, 530, 22), worldStatus, new Color(0.8f, 0.9f, 1f)); y += 22; }
                }
            }
            else
            {
                if (name.Trim().Length == 0)
                    Ui.Label(new Rect(b.x, y + 3, 530, 22), L.T("Gib oben einen Namen ein, bevor du beitrittst.", "Enter a name above before joining."), new Color(1f, 0.8f, 0.5f));
                else
                    Ui.Label(new Rect(b.x, y + 3, 530, 22), rows.Count == 0 ? L.T("Kein Hub eingetragen. Füge unten eine Adresse hinzu oder starte einen Server.", "No hub set. Add an address below or start a server.") : L.T("Tritt einem Raum bei oder erstelle unten einen eigenen.", "Join a room or create your own below."));
                y += 30;
            }

            // Liste: pro Hub eine Kopfzeile, darunter seine Räume
            const float rowH = 30f;
            float listBottom = b.yMax - 92f;
            int visible = Mathf.Max(1, (int)((listBottom - y) / rowH));
            var items = new List<KeyValuePair<HubRow, RoomInfo>>();
            foreach (var hub in rows)
            {
                items.Add(new KeyValuePair<HubRow, RoomInfo>(hub, null));
                var hs = hub.Status;
                if (hs != null && hs.Online) foreach (var ri in hs.Rooms) items.Add(new KeyValuePair<HubRow, RoomInfo>(hub, ri));
            }
            if (selectedHub == null || !rows.Contains(selectedHub)) selectedHub = rows.Count > 0 ? rows[0] : null;
            Rect listRect = new Rect(b.x, y, b.width, visible * rowH);
            serverScroll = Ui.Scroll(listRect, serverScroll, items.Count, visible);
            bool canJoin = !net.Connected && !net.Connecting && cfg.PlayerName.Trim().Length > 0;
            for (int i = 0; i < visible && i + serverScroll < items.Count; i++)
            {
                HubRow hub = items[i + serverScroll].Key; RoomInfo room = items[i + serverScroll].Value;
                HubStatus st = hub.Status;
                Rect r = new Rect(b.x, y + i * rowH, b.width, rowH - 3);
                if (room == null)
                {
                    // Hub-Kopfzeile
                    Ui.Panel(r, hub == selectedHub ? new Color(0.2f, 0.35f, 0.5f, 1f) : new Color(0.18f, 0.18f, 0.22f, 1f));
                    string text; Color col;
                    if (st == null) { text = hub.Address + L.T("  -  wird abgefragt ...", "  -  checking ..."); col = Color.gray; }
                    else if (!st.Online) { text = hub.Address + L.T("  -  nicht erreichbar: ", "  -  unreachable: ") + L.Hub(st.Error); col = new Color(1f, 0.55f, 0.5f); }
                    else if (!st.Compatible) { text = st.Name + (Proto.Version < st.ProtoVersion ? L.T("  -  deine Mod ist zu alt, bitte auf ", "  -  your mod is too old, please update to ") + st.ModVersion + L.T(" aktualisieren", "") : L.T("  -  der Hub ist älter als deine Mod", "  -  the hub is older than your mod")); col = new Color(1f, 0.7f, 0.4f); }
                    else { text = st.Name + "  -  " + st.Rooms.Count + L.T(" Räume, ", " rooms, ") + st.TotalPlayers + L.T(" Spieler, ", " players, ") + st.PingMs + " ms" + (st.NewerModAvailable ? L.T("  -  NEU: Version ", "  -  NEW: version ") + st.ModVersion + L.T(" verfügbar!", " available!") : ""); col = st.NewerModAvailable ? new Color(0.6f, 1f, 0.6f) : new Color(1f, 0.92f, 0.6f); }
                    bool donate = st != null && st.Online && st.DonateUrl.Length > 0;
                    Ui.Label(new Rect(r.x + 8, r.y + 4, r.width - (donate ? 320 : 200), 20), text, col);
                    if (donate && Ui.Button(new Rect(r.xMax - 304, r.y + 2, 110, 23), L.T("♥ Unterstützen", "♥ Support"), true, true)) OpenDonate(st);
                    if (rows.Count > 1 && hub != selectedHub && Ui.Button(new Rect(r.xMax - 188, r.y + 2, 96, 23), L.T("Auswählen", "Select"))) selectedHub = hub;
                    if (!hub.FromHubFile && Ui.Button(new Rect(r.xMax - 86, r.y + 2, 80, 23), L.T("Entfernen", "Remove"))) { rows.Remove(hub); SaveServers(); break; }
                }
                else
                {
                    Ui.Panel(r, new Color(0.28f, 0.28f, 0.33f, 1f));
                    string text = room.Name + (room.Password ? L.T("  [Passwort]", "  [password]") : "") + "   " + room.Players + "/" + st.MaxPlayers
                        + (room.HasWorld ? "" : L.T("   noch keine Welt", "   no world yet")) + (room.SimName.Length > 0 ? L.T("   simuliert: ", "   simulating: ") + room.SimName : "");
                    bool mine = cfg.GetKey(hub.Address, room.Id).Length > 0;
                    Ui.Label(new Rect(r.x + 22, r.y + 4, r.width - 140, 20), text, mine ? new Color(0.6f, 1f, 0.6f) : Color.white);
                    bool ok = canJoin && st.Compatible && room.Players < st.MaxPlayers;
                    if (Ui.Button(new Rect(r.xMax - 106, r.y + 2, 100, 23), L.T("Beitreten", "Join"), ok, ok)) JoinRoom(hub, room);
                }
            }
            if (items.Count > visible)
                Ui.Label(new Rect(b.xMax - 150, listRect.yMax - 2, 150, 18), L.T("Mausrad: mehr", "Mouse wheel: more"), Color.gray, TextAnchor.UpperRight);

            // Raum erstellen
            float ay = b.yMax - 84f;
            Ui.Label(new Rect(b.x, ay + 3, 80, 22), L.T("Raumname:", "Room name:"));
            roomNameInput = Ui.TextField(new Rect(b.x + 80, ay, 240, 24), roomNameInput, 5, Proto.MaxRoomNameLength);
            bool hubOk = selectedHub != null && selectedHub.Status != null && selectedHub.Status.Online && selectedHub.Status.Compatible;
            bool create = Ui.Button(new Rect(b.x + 326, ay, 210, 24), L.T("Raum erstellen", "Create room"), canJoin && hubOk, canJoin && hubOk) || (Ui.Focus == 5 && Ui.Submitted && canJoin && hubOk);
            if (create) CreateRoom(selectedHub);

            // Weitere Adresse
            ay += 30f;
            Ui.Label(new Rect(b.x, ay + 3, 80, 22), L.T("Adresse:", "Address:"));
            addressInput = Ui.TextField(new Rect(b.x + 80, ay, 240, 24), addressInput, 3, 80);
            bool add = Ui.Button(new Rect(b.x + 326, ay, 100, 24), L.T("Hinzufügen", "Add")) || (Ui.Focus == 3 && Ui.Submitted);
            if (add)
            {
                string host; int port;
                string a = addressInput.Trim();
                if (!Proto.ParseAddress(a, out host, out port)) SetStatus(L.T("Adresse bitte als IP oder IP:Port eingeben, z. B. 192.168.1.20:7777", "Enter the address as IP or IP:port, e.g. 192.168.1.20:7777"));
                else
                {
                    bool dup = false;
                    foreach (var r in rows) if (r.Address == a) dup = true;
                    if (!dup) { var row = new HubRow { Address = a }; rows.Add(row); SaveServers(); Refresh(row); }
                    addressInput = ""; Ui.Focus = 0;
                }
            }
            if (Ui.Button(new Rect(b.x + 432, ay, 104, 24), L.T("Aktualisieren", "Refresh"))) { RefreshAll(); cfg.Save(); }
            ay += 28f;
            if (Ui.Button(new Rect(b.x, ay, 250, 24), L.T("Server auf diesem PC starten", "Start server on this PC"))) StartLocalServer();
            var ast = selectedHub != null ? selectedHub.Status : null;
            if (ast != null && ast.Online && ast.AlphaAvailable)
            {
                // Alpha-Version vom Hub (für Tester mit Passwort)
                Ui.Label(new Rect(b.x + 258, ay + 3, 90, 22), "Alpha " + ast.AlphaVersion + ":", new Color(0.7f, 1f, 0.7f));
                alphaInput = Ui.TextField(new Rect(b.x + 346, ay, 96, 24), alphaInput, 7, 64, true);
                bool can = !alphaBusy && alphaInput.Length > 0;
                if (Ui.Button(new Rect(b.x + 446, ay, 90, 24), alphaBusy ? L.T("lädt ...", "loading ...") : L.T("Laden", "Download"), can, can) || (Ui.Focus == 7 && Ui.Submitted && can))
                    StartAlphaDownload(selectedHub.Address, alphaInput);
            }
            else Ui.Label(new Rect(b.x + 260, ay + 3, 280, 22), L.T("Passwort oben gilt für Beitreten und Erstellen", "Password above is used for joining and creating"), Color.gray);
        }

        void DrawPlayers(Rect b)
        {
            if (!net.Connected)
            {
                Ui.Label(new Rect(b.x, b.y + 4, b.width, 22), L.T("Nicht verbunden. Tritt im Tab \"Server\" einem Server bei.", "Not connected. Join a server in the \"Server\" tab."));
                return;
            }
            bool playing = Bridge.IsPlaying();
            int seed = playing ? Bridge.Seed() : 0;
            Camera cam = null; try { cam = Camera.main; } catch { }
            string hostBuild = null;
            Remote me; if (remotes.TryGetValue(net.MyId, out me)) hostBuild = me.Info.Build;

            float y = b.y;
            // Wer simuliert, wer spiegelt
            string roleText; Color roleColor = new Color(0.8f, 0.9f, 1f);
            if (role == Role.Simulator) roleText = L.T("Du simulierst: ", "You are simulating: ") + Sync.SentLast + L.T(" Welpen/Tiere, ", " pups/animals, ") + RigidSync.SentLast + L.T(" Physik, ", " physics, ") + BuildSync.Parts + L.T(" Bauteile. Senden: ", " build parts. Sending: ") + net.SendRateKBs + " KB/s" + (net.DroppedEntityFrames > 0 ? L.T(", verworfen: ", ", dropped: ") + net.DroppedEntityFrames : "");
            else if (role == Role.Mirror) roleText = L.T("Du spiegelst ", "You are mirroring ") + NameOf(net.SimOwner) + ": " + Sync.Tracked + L.T(" Welpen/Tiere, ", " pups/animals, ") + RigidSync.Tracked + L.T(" Physik, ", " physics, ") + BuildSync.Parts + L.T(" Bauteile (in Bewegung: ", " build parts (moving: ") + (Sync.Moving + RigidSync.Moving) + ").";
            else if (!synced) { roleText = L.T("Kein Abgleich: Lade im Tab \"Server\" die Welt vom Server oder lade deine hoch.", "Not syncing: load the world from the server or upload yours in the \"Server\" tab."); roleColor = new Color(1f, 0.8f, 0.5f); }
            else if (!playing) roleText = L.T("Kein Abgleich, solange du im Menü bist.", "Not syncing while you are in the menu.");
            else roleText = L.T("Kein Abgleich: Der simulierende Spieler ist nicht in dieser Welt.", "Not syncing: the simulating player is not in this world.");
            Ui.Label(new Rect(b.x, y, b.width - 190, 22), roleText, roleColor);
            bool canTake = synced && playing && net.SimOwner != 0 && !net.IsSim && (net.IsAdmin || net.FreeTake);
            if (confirmTake)
            {
                if (Ui.Button(new Rect(b.xMax - 186, y - 2, 90, 24), L.T("Ja", "Yes"), true, true)) { confirmTake = false; net.SendLock(Proto.SimLock, Proto.LockTake); }
                if (Ui.Button(new Rect(b.xMax - 90, y - 2, 90, 24), L.T("Nein", "No"))) confirmTake = false;
            }
            else if (Ui.Button(new Rect(b.xMax - 186, y - 2, 186, 24), L.T("Simulation übernehmen", "Take over simulation"), canTake)) confirmTake = true;
            y += 28;
            int shown = 0;
            foreach (var r in remotes.Values)
            {
                if (shown >= 5) { Ui.Label(new Rect(b.x, y, b.width, 20), L.T("... und ", "... and ") + (remotes.Count - shown) + L.T(" weitere", " more"), Color.gray); y += 20; break; }
                string where;
                if (r.Info.Id == net.MyId) where = L.T("du", "you");
                else if (!r.Info.HasState || (r.Info.State.Flags & Proto.FlagInWorld) == 0) where = L.T("im Menü", "in menu");
                else if (!playing) where = L.T("im Spiel", "in game");
                else if (r.Info.State.Seed != seed) where = L.T("in einer anderen Welt", "in another world");
                else if (cam != null) where = (int)(new Vector3(r.Info.State.X, r.Info.State.Y, r.Info.State.Z) - cam.transform.position).magnitude + L.T(" m entfernt", " m away");
                else where = L.T("in deiner Welt", "in your world");
                if (r.Info.HasState && (r.Info.State.Flags & Proto.FlagSleeping) != 0) where += L.T(", schläft", ", asleep");
                if (!IsCurrent(r.Info.Id)) where += L.T("  [alte Mod-Version]", "  [old mod version]");
                string line = r.Info.Name + (r.Info.Admin ? L.T("  [Leitung]", "  [owner]") : "") + (r.Info.Id == net.SimOwner ? L.T("  (simuliert)", "  (simulating)") : "") + "  -  " + where;
                bool mismatch = hostBuild != null && r.Info.Build != hostBuild;
                if (mismatch) line += L.T("  [andere Spielversion!]", "  [different game version!]");
                if (net.IsAdmin && r.Info.Id != net.MyId)
                {
                    if (Ui.Button(new Rect(b.xMax - 186, y - 1, 96, 20), L.T("Sim geben", "Give sim"), r.Info.Id != net.SimOwner)) net.GiveLock(Proto.SimLock, r.Info.Id);
                    if (Ui.Button(new Rect(b.xMax - 364, y - 1, 70, 20), L.T("Welpe", "Pup"), !net.IsPupPlayer(r.Info.Id) && r.Info.Id != net.WolfPlayer && r.Fx == null)) { net.PupInvite(r.Info.Id); AddChat("* " + L.T("Welpen-Einladung an ", "Pup invitation sent to ") + r.Info.Name + L.T(" geschickt.", ".")); }
                    if (Ui.Button(new Rect(b.xMax - 290, y - 1, 100, 20), "Wolf Mama", r.Info.Id != net.WolfPlayer && !net.IsPupPlayer(r.Info.Id) && r.Fx == null)) { net.WolfInvite(r.Info.Id); AddChat("* " + L.T("Einladung an ", "Invitation sent to ") + r.Info.Name + L.T(" geschickt.", ".")); }
                    if (Ui.Button(new Rect(b.xMax - 86, y - 1, 86, 20), L.T("Entfernen", "Remove"), r.Fx == null && !r.Info.Admin, kickMenu == r.Info.Id)) kickMenu = kickMenu == r.Info.Id ? 0 : r.Info.Id;
                }
                if (r.Info.Id == net.WolfPlayer) line += L.T("  [Wolf Mama]", "  [Wolf Mama]");
                if (net.IsPupPlayer(r.Info.Id)) line += L.T("  [Welpe]", "  [pup]");
                Ui.Label(new Rect(b.x, y, b.width - (net.IsAdmin ? 368 : 190), 20), line, r.Fx != null ? new Color(1f, 0.4f, 0.4f) : mismatch ? new Color(1f, 0.7f, 0.4f) : (r.Info.Id == net.SimOwner ? new Color(1f, 0.9f, 0.5f) : Color.white));
                y += 22; shown++;
                if (net.IsAdmin && kickMenu == r.Info.Id)
                {
                    // Wie entfernen?
                    float bx = b.x + 12, bw = (b.width - 12 - 3 * 6) / 4f;
                    int id = r.Info.Id; string who = r.Info.Name;
                    bool fx = false, ban = false, go = false;
                    if (Ui.Button(new Rect(bx, y, bw, 22), L.T("Mit Widdern", "With rams"), true, true)) { go = true; fx = true; }
                    if (Ui.Button(new Rect(bx + (bw + 6), y, bw, 22), L.T("Widder + Sperre", "Rams + ban"))) { go = true; fx = true; ban = true; }
                    if (Ui.Button(new Rect(bx + 2 * (bw + 6), y, bw, 22), L.T("Einfach so", "Just kick"))) go = true;
                    if (Ui.Button(new Rect(bx + 3 * (bw + 6), y, bw, 22), L.T("Abbrechen", "Cancel"))) kickMenu = 0;
                    y += 26;
                    if (go)
                    {
                        kickMenu = 0;
                        net.Kick(id, fx, ban);
                        suspect = BaseName(who);
                        net.RequestHistory();
                        AddChat(L.T("* Tipp: Im Tab \"Zurücksetzen\" kannst du die Welt auf einen Stand vor ", "* Tip: in the \"Rollback\" tab you can reset the world to a save from before ") + suspect + L.T(" laden.", " joined."));
                        break;
                    }
                }
            }
            // Wolf Mama und Welpen-Obergrenze
            {
                string wtext = net.WolfPlayer == 0 ? L.T("Wolf Mama: läuft selbst", "Wolf Mama: on her own") : L.T("Wolf Mama: ", "Wolf Mama: ") + (net.WolfPlayer == net.MyId ? L.T("du", "you") : NameOf(net.WolfPlayer));
                Ui.Label(new Rect(b.x, y + 2, 200, 20), wtext, new Color(0.95f, 0.8f, 1f));
                float bx = b.x + 200;
                if (net.WolfPlayer != 0 && (net.IsAdmin || net.WolfPlayer == net.MyId) && Ui.Button(new Rect(bx, y, 90, 22), L.T("Beenden", "Stop"))) net.WolfEnd();
                else if (net.WolfPlayer == 0 && net.IsAdmin && Ui.Button(new Rect(bx, y, 90, 22), L.T("Selbst", "Myself"))) net.WolfInvite(net.MyId);
                float cx = b.xMax - 236;
                Ui.Label(new Rect(cx, y + 2, 110, 20), L.T("Welpen max.:", "Pup cap:"), Color.gray);
                if (net.IsAdmin && Ui.Button(new Rect(cx + 108, y, 24, 22), "-")) net.SetPupCap(Mathf.Max(0, net.PupCap - (net.PupCap > 10000 ? 5000 : 1000)));
                Ui.Label(new Rect(cx + 134, y + 2, 72, 20), net.PupCap.ToString(), Color.white, TextAnchor.UpperCenter);
                if (net.IsAdmin && Ui.Button(new Rect(cx + 208, y, 24, 22), "+")) net.SetPupCap(Mathf.Min(Proto.MaxPupCap, net.PupCap + (net.PupCap >= 10000 ? 5000 : 1000)));
                y += 26;
                // Welpen-Spieler
                {
                    bool mePup = net.IsPupPlayer(net.MyId);
                    int others = 0; foreach (int id in net.PupPlayers) if (id != net.MyId) others++;
                    Ui.Label(new Rect(b.x, y + 2, 200, 20), L.T("Welpen-Spieler: ", "Pup players: ") + net.PupPlayers.Length + (mePup ? L.T(" (du)", " (you)") : ""), new Color(1f, 0.85f, 0.7f));
                    // nach einem Klick kurz sperren, bis der Hub geantwortet hat (sonst springt es bei Doppelklicks hin und her)
                    bool canPup = Time.unscaledTime - pupClickAt > 1.5f || mePup != pupClickWas;
                    if (mePup && Ui.Button(new Rect(b.x + 200, y, 130, 22), L.T("Kein Welpe mehr", "Stop being a pup"), canPup)) { net.PupEnd(net.MyId); pupClickAt = Time.unscaledTime; pupClickWas = mePup; }
                    else if (!mePup && net.IsAdmin && net.WolfPlayer != net.MyId && Ui.Button(new Rect(b.x + 200, y, 130, 22), L.T("Ich als Welpe", "Me as a pup"), canPup)) { net.PupInvite(net.MyId); pupClickAt = Time.unscaledTime; pupClickWas = mePup; }
                    if (net.IsAdmin && others > 0 && Ui.Button(new Rect(b.x + 336, y, 150, 22), L.T("Alle zurückverwandeln", "Turn all back")))
                        foreach (int id in net.PupPlayers) if (id != net.MyId) net.PupEnd(id);
                    y += 26;
                    if (net.IsSim && PupRole.Info.Length > 0) { Ui.Label(new Rect(b.x, y, b.width, 20), PupRole.Info, Color.gray); y += 20; }
                }
                if (net.IsSim && SleepSync.LastInfo.Length > 0) { Ui.Label(new Rect(b.x, y, b.width, 20), SleepSync.LastInfo, Color.gray); y += 20; }
            }
            y += 6;

            // Chat
            const float lineH = 19f;
            float inputY = b.yMax - 26f;
            Rect chatRect = new Rect(b.x, y, b.width, inputY - y - 6f);
            Ui.Panel(chatRect, new Color(0.2f, 0.2f, 0.25f, 1f));
            int visible = Mathf.Max(1, (int)((chatRect.height - 6f) / lineH));
            chatScroll = Ui.Scroll(chatRect, chatScroll, chat.Count, visible);
            for (int i = 0; i < visible && i + chatScroll < chat.Count; i++)
            {
                string line = chat[i + chatScroll];
                if (line.Length > 78) line = line.Substring(0, 77) + "…";
                Ui.Label(new Rect(chatRect.x + 6, chatRect.y + 3 + i * lineH, chatRect.width - 12, lineH + 2), line, line.StartsWith("*") ? new Color(0.7f, 0.8f, 0.9f) : Color.white);
            }
            chatInput = Ui.TextField(new Rect(b.x, inputY, b.width - 96, 24), chatInput, 4, Proto.MaxChatLength);
            bool send = Ui.Button(new Rect(b.xMax - 90, inputY, 90, 24), L.T("Senden", "Send")) || (Ui.Focus == 4 && Ui.Submitted);
            if (send && chatInput.Trim().Length > 0) { net.SendChat(chatInput); chatInput = ""; Ui.Focus = 4; }
        }

        void StartAlphaDownload(string address, string password)
        {
            alphaBusy = true; alphaResult = null;
            SetStatus(L.T("Lade Alpha-Version ...", "Downloading alpha version ..."));
            var th = new Thread(() =>
            {
                NetClient.AlphaResult res;
                try { res = NetClient.DownloadAlpha(address, password); }
                catch (Exception e) { res = new NetClient.AlphaResult { Error = e.Message }; }
                alphaResult = res;
            });
            th.IsBackground = true; th.Start();
        }

        /// Hauptthread: fertigen Alpha-Download installieren.
        void TickAlpha()
        {
            var res = alphaResult;
            if (res == null) return;
            alphaResult = null; alphaBusy = false;
            if (!res.Ok) { SetStatus(L.T("Alpha: ", "Alpha: ") + L.Hub(res.Error)); return; }
            alphaInput = "";
            string msg = AlphaUpdate.Install(res);
            SetStatus(msg);
            AddChat("* " + msg);
        }

        void OpenDonate(HubStatus st)
        {
            try
            {
                Application.OpenURL(st.DonateUrl);
                string host = st.DonateUrl.Substring(8); int slash = host.IndexOf('/'); if (slash > 0) host = host.Substring(0, slash);
                SetStatus((st.DonateText.Length > 0 ? st.DonateText + "  " : "") + L.T("(öffnet ", "(opens ") + host + L.T(" im Browser)", " in your browser)"));
            }
            catch (Exception e) { SetStatus(L.T("Link konnte nicht geöffnet werden: ", "Could not open the link: ") + e.Message); }
        }

        static string BaseName(string name)
        {
            // "Tom (2)" -> "Tom" (der Hub hängt bei doppelten Namen eine Nummer an)
            int p = name.LastIndexOf(" (");
            if (p > 0 && name.EndsWith(")")) { int dummy; if (int.TryParse(name.Substring(p + 2, name.Length - p - 3), out dummy)) return name.Substring(0, p); }
            return name;
        }

        string NoteText(string info)
        {
            if (info == null) return "";
            if (info.StartsWith("join:")) return L.T("vor Beitritt von ", "before ") + info.Substring(5) + L.T("", " joined");
            if (info.StartsWith("restore:")) return L.T("zurückgesetzt auf Stand ", "reset to save ") + info.Substring(8);
            if (info.StartsWith("seed=")) return L.T("Spielstand", "game save");
            if (info.StartsWith("save:")) return L.T("vom Server angefordert", "requested by the server");
            return info;
        }

        static string Ago(double seconds)
        {
            if (seconds < 90) return L.T("vor ", "") + (int)seconds + " s" + L.T("", " ago");
            if (seconds < 5400) return L.T("vor ", "") + (int)(seconds / 60) + " min" + L.T("", " ago");
            if (seconds < 172800) return L.T("vor ", "") + (int)(seconds / 3600) + " h" + L.T("", " ago");
            return L.T("vor ", "") + (int)(seconds / 86400) + L.T(" Tagen", " days ago");
        }

        long SuspectJoin()
        {
            if (history == null || suspect.Length == 0) return 0;
            foreach (var j in history.FirstJoins) if (string.Equals(j.Key, suspect, StringComparison.OrdinalIgnoreCase)) return j.Value;
            return 0;
        }

        /// Stand liegt vor dem Auftauchen des Verdächtigen (bzw. ist dessen Beitritts-Sicherung).
        bool SafeFrom(HistoryEntry h, long join)
        {
            if (join == 0) return true;
            if (h.Ticks <= join) return true;
            return h.Info != null && h.Info.StartsWith("join:") && string.Equals(BaseName(h.Info.Substring(5)), suspect, StringComparison.OrdinalIgnoreCase) && h.Ticks - join < 600000000L * 3;
        }

        void DrawRollback(Rect b)
        {
            float y = b.y;
            if (!net.Connected) { Ui.Label(new Rect(b.x, y + 4, b.width, 22), L.T("Nicht verbunden.", "Not connected.")); return; }
            if (!net.IsAdmin) { Ui.Label(new Rect(b.x, y + 4, b.width, 44), L.T("Nur die Raum-Leitung kann die Welt zurücksetzen.", "Only the room owner can reset the world.")); return; }
            if (Ui.Button(new Rect(b.xMax - 130, y, 130, 24), L.T("Aktualisieren", "Refresh"))) net.RequestHistory();
            if (history == null) { Ui.Label(new Rect(b.x, y + 4, b.width - 140, 22), L.T("Lade Verlauf ...", "Loading history ...")); return; }

            // Verdächtigen auswählen (Spieler in Reihenfolge ihres ersten Beitritts)
            var names = new List<KeyValuePair<string, long>>(history.FirstJoins);
            names.Sort((a, c) => c.Value.CompareTo(a.Value));
            int idx = -1;
            for (int i = 0; i < names.Count; i++) if (string.Equals(names[i].Key, suspect, StringComparison.OrdinalIgnoreCase)) idx = i;
            Ui.Label(new Rect(b.x, y + 3, 150, 22), L.T("Vor Ankunft von:", "Before arrival of:"));
            if (Ui.Button(new Rect(b.x + 150, y, 26, 24), "<", names.Count > 0)) { idx = idx <= 0 ? names.Count - 1 : idx - 1; suspect = names[idx].Key; confirmRestore = 0; }
            Ui.Label(new Rect(b.x + 182, y + 3, 170, 22), idx >= 0 ? names[idx].Key : L.T("(niemand gewählt)", "(nobody selected)"), new Color(1f, 0.85f, 0.5f), TextAnchor.UpperCenter);
            if (Ui.Button(new Rect(b.x + 356, y, 26, 24), ">", names.Count > 0)) { idx = idx >= names.Count - 1 ? 0 : idx + 1; suspect = names[idx].Key; confirmRestore = 0; }
            if (idx < 0) suspect = "";
            y += 30;
            long join = SuspectJoin();
            double drift = Time.unscaledTime - historyAt;
            if (join != 0)
                Ui.Label(new Rect(b.x, y, b.width, 20), suspect + L.T(" kam zuerst ", " first came ") + Ago((history.ServerNow - join) / 10000000.0 + drift) + L.T(". Grün = Stand davor.", ". Green = save from before."), new Color(0.75f, 0.8f, 0.9f));
            else
                Ui.Label(new Rect(b.x, y, b.width, 20), L.T("Wähle oben, vor wessen Ankunft zurückgesetzt werden soll.", "Pick above whose arrival you want to undo."), new Color(0.75f, 0.8f, 0.9f));
            y += 24;

            float bottom = b.yMax - (confirmRestore != 0 ? 34 : 0);
            Rect list = new Rect(b.x, y, b.width, bottom - y);
            Ui.Panel(list, new Color(0.2f, 0.2f, 0.25f, 1f));
            const float rowH = 24f;
            int visible = Mathf.Max(1, (int)((list.height - 6) / rowH));
            var entries = new List<HistoryEntry>(history.Entries);
            entries.Reverse();   // neueste zuerst
            if (entries.Count == 0) Ui.Label(new Rect(list.x + 8, list.y + 6, list.width - 16, 22), L.T("Noch keine Sicherungen auf dem Hub.", "No saves on the hub yet."), Color.gray);
            histScroll = Ui.Scroll(list, histScroll, entries.Count, visible);
            bool firstSafeMarked = false;
            for (int i = 0; i < entries.Count; i++)
            {
                var h = entries[i];
                bool safe = SafeFrom(h, join);
                bool best = safe && join != 0 && !firstSafeMarked;
                if (safe) firstSafeMarked = true;
                int row = i - histScroll;
                if (row < 0 || row >= visible) continue;
                float ry = list.y + 3 + row * rowH;
                double age = (history.ServerNow - h.Ticks) / 10000000.0 + drift;
                string text = L.T("Stand ", "Save ") + h.Version + "  ·  " + Ago(age) + "  ·  " + NoteText(h.Info) + (h.Version == history.Current ? L.T("  (aktuell)", "  (current)") : "") + (best ? L.T("  ← empfohlen", "  ← suggested") : "");
                Color col = join == 0 ? Color.white : safe ? new Color(0.55f, 1f, 0.55f) : new Color(1f, 0.55f, 0.5f);
                Ui.Label(new Rect(list.x + 8, ry + 2, list.width - 110, 22), text, col);
                if (h.Version != history.Current && Ui.Button(new Rect(list.xMax - 96, ry, 88, 22), L.T("Laden", "Load"), true, confirmRestore == h.Version)) confirmRestore = h.Version;
            }
            if (confirmRestore != 0)
            {
                float cy = b.yMax - 28;
                Ui.Label(new Rect(b.x, cy + 3, b.width - 200, 22), L.T("Stand ", "Load save ") + confirmRestore + L.T(" laden? Alle laden die Welt neu.", "? Everyone reloads the world."), new Color(1f, 0.85f, 0.5f));
                if (Ui.Button(new Rect(b.xMax - 196, cy, 96, 24), L.T("Ja, laden", "Yes, load"), true, true)) { net.Restore(confirmRestore); confirmRestore = 0; }
                if (Ui.Button(new Rect(b.xMax - 94, cy, 94, 24), L.T("Nein", "No"))) confirmRestore = 0;
            }
        }

        void DrawTest(Rect b)
        {
            float y = b.y;
            bool playing = Bridge.IsPlaying();
            int inst = Bridge.InstanceCount();
            Ui.Label(new Rect(b.x, y, b.width, 22), "FPS: " + fps.ToString("0") + L.T("     Instanzen im Spiel: ", "     Instances in game: ") + (inst >= 0 ? inst.ToString() : "-") + L.T(" von 65535     Test-Welpen: ", " of 65535     Test pups: ") + Bridge.TestPupCount);
            y += 26;
            Ui.Label(new Rect(b.x, y, b.width, 40), L.T("Achtung: Test-Welpen sind echte Welpen. Sie werden hungrig und landen im Spielstand.\nNutze dafür eine eigene Testwelt und speichere sie nicht über deinen richtigen Stand.", "Warning: test pups are real pups. They get hungry and end up in your save.\nUse a separate test world and do not save it over your real save."), new Color(1f, 0.8f, 0.5f));
            y += 46;
            if (!playing) { Ui.Label(new Rect(b.x, y, b.width, 22), L.T("Starte oder lade zuerst eine Welt.", "Start or load a world first.")); return; }

            bool busy = spawnQueue > 0 || benchStep >= 0;
            if (!confirmTest && Bridge.TestPupCount == 0 && !busy)
            {
                if (Ui.Button(new Rect(b.x, y, 300, 26), L.T("Verstanden, Test freischalten", "Understood, unlock test"), true, true)) confirmTest = true;
                return;
            }
            int[] amounts = { 100, 1000, 5000, 10000 };
            for (int i = 0; i < amounts.Length; i++)
                if (Ui.Button(new Rect(b.x + i * 134, y, 128, 26), "+ " + amounts[i] + L.T(" Welpen", " pups"), !busy)) { spawnQueue = amounts[i]; confirmTest = true; }
            y += 34;
            if (Ui.Button(new Rect(b.x, y, 262, 26), L.T("Automatischer Benchmark (bis 40.000)", "Automatic benchmark (up to 40,000)"), !busy, !busy))
            { benchLines.Clear(); benchStep = 0; benchPhase = 0; benchTimer = 0; confirmTest = true; }
            if (Ui.Button(new Rect(b.x + 268, y, 128, 26), L.T("Abbrechen", "Cancel"), busy)) { if (benchStep >= 0) FinishBench(L.T("Abgebrochen", "Cancelled")); spawnQueue = 0; }
            if (Ui.Button(new Rect(b.x + 402, y, 134, 26), L.T("Test-Welpen löschen", "Delete test pups"), !busy && Bridge.TestPupCount > 0)) testStatus = Bridge.DeleteTestPups();
            y += 36;
            Ui.Label(new Rect(b.x, y, b.width, 22), testStatus, new Color(0.8f, 0.9f, 1f));
            y += 26;
            if (benchLines.Count > 0)
            {
                Ui.Label(new Rect(b.x, y, b.width, 20), L.T("Welpen      Instanzen      FPS      längster Frame", "Pups        Instances      FPS      longest frame"), Color.gray);
                y += 20;
                for (int i = Mathf.Max(0, benchLines.Count - 7); i < benchLines.Count; i++)
                {
                    string[] p = benchLines[i].Split(';');
                    Ui.Label(new Rect(b.x, y, 90, 20), p[0]); Ui.Label(new Rect(b.x + 90, y, 100, 20), p[1]);
                    Ui.Label(new Rect(b.x + 196, y, 70, 20), p[2]); Ui.Label(new Rect(b.x + 262, y, 100, 20), p[3] + " ms");
                    y += 19;
                }
            }
        }
    }
}
