// Einstiegspunkt. Unity Doorstop (winhttp.dll) ruft Doorstop.Entrypoint.Start() beim Spielstart auf.
// Das Spiel liefert abgespeckte Systembibliotheken mit, deshalb kommt die Mod ohne BepInEx aus.
using System;
using System.IO;
using System.Reflection;
using System.Threading;

namespace Doorstop
{
    public static class Entrypoint
    {
        public static void Start()
        {
            try
            {
                FamilyTimeOnline.Log.Init();
                FamilyTimeOnline.Log.Write("Loader gestartet, warte auf das Spiel ...");
                var t = new Thread(WaitForGame);
                t.IsBackground = true;
                t.Start();
            }
            catch { }
        }

        // Eigene Methode mit try/catch (wird dadurch nie eingebettet), damit Unity-Typen erst
        // angefasst werden, wenn Unity sie selbst geladen hat.
        static void CallHook()
        {
            try { FamilyTimeOnline.Bootstrap.Hook(); }
            catch (Exception e) { FamilyTimeOnline.Log.Write("FEHLER beim Einhängen: " + e); }
        }

        static void WaitForGame()
        {
            try
            {
                for (int i = 0; i < 1200; i++)
                {
                    Thread.Sleep(100);
                    bool game = false, engine = false, ui = false;
                    foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        string n = a.GetName().Name;
                        if (n == "Assembly-CSharp") game = true;
                        else if (n == "UnityEngine.CoreModule") engine = true;
                        else if (n == "UnityEngine.UIModule") ui = true;
                    }
                    if (game && engine && ui)
                    {
                        CallHook();
                        return;
                    }
                }
                FamilyTimeOnline.Log.Write("FEHLER: Das Spiel wurde nach 2 Minuten nicht gefunden.");
            }
            catch (Exception e) { FamilyTimeOnline.Log.Write("FEHLER im Loader: " + e); }
        }
    }
}

namespace FamilyTimeOnline
{
    public static class Log
    {
        static string path;
        static readonly object gate = new object();
        public static string ModFolder = "";

        public static void Init()
        {
            try { ModFolder = Path.GetDirectoryName(typeof(Log).Assembly.Location); } catch { }
            if (string.IsNullOrEmpty(ModFolder)) ModFolder = Path.Combine(Directory.GetCurrentDirectory(), "FamilyTimeOnline");
            path = Path.Combine(ModFolder, "log.txt");
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        public static void Write(string msg)
        {
            lock (gate)
            {
                try
                {
                    using (var w = new StreamWriter(path, true))
                        w.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg);
                }
                catch { }
            }
        }
    }

    public static class Bootstrap
    {
        static int created;
        static UnityEngine.Events.UnityAction<UnityEngine.SceneManagement.Scene, UnityEngine.SceneManagement.LoadSceneMode> onScene;
        static Action<UnityEngine.Rendering.ScriptableRenderContext, System.Collections.Generic.List<UnityEngine.Camera>> onRender;
        static UnityEngine.Canvas.WillRenderCanvases onCanvas;

        /// Hängt sich an Ereignisse, die Unity im Hauptthread auslöst. Das erste, das feuert, startet die Mod.
        public static void Hook()
        {
            onScene = (s, m) => Create("sceneLoaded");
            onRender = (c, l) => Create("endContextRendering");
            onCanvas = () => Create("willRenderCanvases");
            try { UnityEngine.SceneManagement.SceneManager.sceneLoaded += onScene; } catch (Exception e) { Log.Write("Hook sceneLoaded: " + e.Message); }
            try { UnityEngine.Rendering.RenderPipelineManager.endContextRendering += onRender; } catch (Exception e) { Log.Write("Hook Rendering: " + e.Message); }
            try { UnityEngine.Canvas.willRenderCanvases += onCanvas; } catch (Exception e) { Log.Write("Hook Canvas: " + e.Message); }
            Log.Write("Spiel gefunden, warte auf den ersten Frame ...");
        }

        static void Create(string source)
        {
            if (Interlocked.Exchange(ref created, 1) != 0) return;
            try
            {
                try { UnityEngine.SceneManagement.SceneManager.sceneLoaded -= onScene; } catch { }
                try { UnityEngine.Rendering.RenderPipelineManager.endContextRendering -= onRender; } catch { }
                try { UnityEngine.Canvas.willRenderCanvases -= onCanvas; } catch { }
                var go = new UnityEngine.GameObject("FamilyTimeOnline");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<OnlineMod>();
                Log.Write("Mod gestartet (über " + source + ").");
            }
            catch (Exception e) { Log.Write("FEHLER beim Start der Mod: " + e); }
        }
    }
}
