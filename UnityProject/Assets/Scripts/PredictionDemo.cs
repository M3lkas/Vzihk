using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Vzihk.Prediction
{
    public sealed partial class PredictionDemo : MonoBehaviour
    {
        private RaceHost host;
        private PredictedRacer client;
        private readonly Dictionary<byte, MopedView> views = new Dictionary<byte, MopedView>();
        private readonly Queue<string> messages = new Queue<string>();
        private Camera chaseCamera;
        private Transform serverGhost;
        private float accumulator;
        private bool nitroPressed, prediction = true, showGhost, settingsOpen;
        private MopedState previousLocal, currentLocal;
        private bool localPoseReady, cameraReady;
        private Vector3 correctionOffset, cameraVelocity;
        private uint lastHostVisualTick;
        private float displayedSpeed, displayedEnergy = 100;
        private string networkAddresses = "";
        private string address = "127.0.0.1", portText = "11004", error = "";
        private int profile;
        private GUIStyle title, label, small, button, box, speedText, statText, centeredSmall;
        private Texture2D panelTexture;
        private bool stylesReady;
        private bool autoDrive;
        private double quitAfter, startedAt;
        private float autoNitroTime = 2, nextSummary;
        private bool autoDesync;
        private readonly Color accent = new Color(.2f, .94f, .72f);
        private readonly Color[] riderColors = { new Color(.2f,.94f,.72f), new Color(1,.49f,.21f), new Color(.53f,.58f,1), new Color(1,.77f,.2f) };
        public bool Running => host != null || client != null;
        public bool StartInReplicationLab;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void StartDemo()
        {
            if (FindAnyObjectByType<PredictionDemo>() == null)
                new GameObject("Vzihk · Prediction Demo").AddComponent<PredictionDemo>();
        }
        private void Awake()
        {
            Application.runInBackground = true;
            Application.targetFrameRate = 120;
            QualitySettings.vSyncCount = 1;
            startedAt = Time.realtimeSinceStartupAsDouble;
            BuildTrack();
            var args = Environment.GetCommandLineArgs();
            string Arg(string key, string fallback = "")
            {
                var i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
            }
            address = Arg("-vz-address", address); portText = Arg("-vz-port", portText);
            autoDrive = args.Contains("-vz-autodrive");
            double.TryParse(Arg("-vz-quit-after", "0"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out quitAfter);
            var p = Arg("-vz-profile"); profile = p == "100" ? 1 : p == "175" ? 2 : 0;
            prediction = Arg("-vz-prediction", "on") != "off";
            var role = Arg("-vz-role");
            replicationOutput=Arg("-vz-profile-output");
            if(role=="replication") OpenReplicationLab(true);
            else if (role == "host") StartHost(); else if (role == "client") StartClient();
            else if(StartInReplicationLab) OpenReplicationLab(false);
        }
        private void Update()
        {
            var now = Time.realtimeSinceStartupAsDouble;
            if (quitAfter > 0 && now - startedAt > quitAfter)
            {
                if(replicationBenchmark!=null && replicationBenchmark.Running)
                    Debug.LogError("Replication benchmark was interrupted before completion");
                Log("SESSION END riders=" + CurrentRiders().Count + " corrections=" + (client?.Corrections ?? 0));
                Application.Quit(); return;
            }
            UpdateReplication(now);
            if(replicationPanel) return;
            host?.Pump(now); client?.Pump(now);
            if (Running)
            {
                if (!settingsOpen && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift))) nitroPressed = true;
                if (Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.Escape)) settingsOpen = !settingsOpen;
                if (Input.GetKeyDown(KeyCode.P)) TogglePrediction();
                if (Input.GetKeyDown(KeyCode.N)) { profile = (profile + 1) % 3; ApplyProfile(); }
                if (Input.GetKeyDown(KeyCode.R)) client?.ForceDesync();
                if (Input.GetKeyDown(KeyCode.B)) ToggleReplicationMode();
            }
            accumulator += Math.Min(Time.unscaledDeltaTime, .2f);
            for (int tick = 0; accumulator >= MopedSimulation.TickSeconds && tick < 7; tick++)
            {
                accumulator -= MopedSimulation.TickSeconds;
                var input = ReadDriving();
                if (!localPoseReady && OwnId() != 0)
                {
                    previousLocal = currentLocal = OwnState(); localPoseReady = true;
                }
                if (localPoseReady) previousLocal = currentLocal;
                if (host != null) host.Tick(input);
                if (client != null) client.Tick(input);
                if (localPoseReady) currentLocal = OwnState();
                nitroPressed = false;
            }
            if (autoDrive && client != null && client.Connected && now - startedAt > 8 && !autoDesync && prediction)
            {
                client.ForceDesync(); autoDesync = true;
            }
            if (Running && autoDrive && now - startedAt >= nextSummary)
            {
                nextSummary += 3;
                Debug.Log("VZ STATE riders=" + CurrentRiders().Count + " pending=" + (client?.PendingCount ?? 0) +
                    " rtt=" + (client?.RttMs ?? 0).ToString("F0") + " corrections=" + (client?.Corrections ?? 0));
            }
            if (host != null && host.TickNumber != lastHostVisualTick)
            {
                lastHostVisualTick = host.TickNumber;
                PushVisualFrame(host.TickNumber, host.Riders, now);
            }
        }
        private void LateUpdate()
        {
            UpdateWorldVisuals();
            if(replicationPanel) return;
            correctionOffset *= Mathf.Exp(-12 * Time.unscaledDeltaTime);
            UpdateViews();
            var state = OwnState();
            var blend = 1 - Mathf.Exp(-12 * Time.unscaledDeltaTime);
            displayedSpeed = Mathf.Lerp(displayedSpeed, state.Speed * 3.6f, blend);
            displayedEnergy = Mathf.Lerp(displayedEnergy, state.Energy, blend);
            if (state.Energy <= 0 && displayedEnergy < 1) displayedEnergy = 0;
        }
        private RiderInput ReadDriving()
        {
            if (autoDrive)
            {
                var state = OwnState();
                // Aim around the four outer corners; this is only optional demo INPUT, not server AI.
                var corners = new[] { new Vector2(18,-29), new Vector2(18,29), new Vector2(-18,29), new Vector2(-18,-29) };
                var nearest = 0; var distance = float.MaxValue;
                for (var i = 0; i < corners.Length; i++)
                {
                    var d = Vector2.Distance(new Vector2(state.X, state.Z), corners[i]);
                    if (d < distance) { nearest = i; distance = d; }
                }
                var next = corners[(nearest + (distance < 14 ? 1 : 0)) % corners.Length];
                var delta = next - new Vector2(state.X, state.Z);
                var desired = Mathf.Atan2(delta.x, delta.y);
                var angle = Mathf.DeltaAngle(state.Yaw * Mathf.Rad2Deg, desired * Mathf.Rad2Deg);
                var elapsed = (float)(Time.realtimeSinceStartupAsDouble - startedAt);
                var nitro = elapsed > autoNitroTime;
                if (nitro) autoNitroTime += 3.5f;
                return new RiderInput { Throttle = 1, Steering = (sbyte)(Mathf.Abs(angle) > 7 ? Math.Sign(angle) : 0), Nitro = nitro };
            }
            if (settingsOpen) return default;
            var throttle = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1 :
                Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? -1 : 0;
            var turn = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1 : 0) -
                (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1 : 0);
            return new RiderInput { Throttle = (sbyte)throttle, Steering = (sbyte)turn, Nitro = nitroPressed };
        }
        private void StartHost()
        {
            try
            {
                Disconnect();
                if (!int.TryParse(portText, out var port) || port < 1024 || port > 65535) throw new ArgumentException("Порт: 1024–65535");
                host = new RaceHost(port); host.Log = Log; Log("Сервер открыт · UDP " + port); error = "";
                networkAddresses = string.Join("   ·   ", System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(adapter => adapter.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                    .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
                    .Select(entry => entry.Address)
                    .Where(ip => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ip) && !ip.ToString().StartsWith("169.254."))
                    .Select(ip => ip.ToString()).Distinct());
            }
            catch (Exception ex) { error = ex.Message; }
        }
        private void StartClient()
        {
            try
            {
                Disconnect();
                if (!int.TryParse(portText, out var port) || port < 1024 || port > 65535) throw new ArgumentException("Порт: 1024–65535");
                client = new PredictedRacer(address.Trim(), port); client.Log = Log;
                client.SnapshotReceived += ReconcileVisuals;
                client.FrameReceived += PushVisualFrame;
                client.SetPrediction(prediction); ApplyProfile(); error = "";
            }
            catch (Exception ex) { error = ex.Message; }
        }
        private void Disconnect()
        {
            host?.Dispose(); client?.Dispose(); host = null; client = null;
            accumulator = 0; nitroPressed = false; settingsOpen = false;
            localPoseReady = cameraReady = false; correctionOffset = cameraVelocity = Vector3.zero;
            lastHostVisualTick = 0; displayedSpeed = 0; displayedEnergy = 100;
            foreach (var view in views.Values) if (view.Root != null) Destroy(view.Root.gameObject);
            views.Clear();
            if (serverGhost != null) { Destroy(serverGhost.gameObject); serverGhost = null; }
        }
        private void TogglePrediction()
        {
            prediction = !prediction; client?.SetPrediction(prediction);
            localPoseReady = false; correctionOffset = Vector3.zero;
        }
        private void ApplyProfile()
        {
            if (profile == 0) client?.SetProfile(0, 0, 0);
            else if (profile == 1) client?.SetProfile(100, 0, 0);
            else client?.SetProfile(175, 25, 5);
            Log("Профиль: " + ProfileName());
        }
        private string ProfileName() { return profile == 0 ? "Без задержки" : profile == 1 ? "100 мс · 0% потерь" : "175 ±25 мс · 5% потерь"; }
        private IReadOnlyList<RiderSnapshot> CurrentRiders()
        {
            if (host != null) return host.Riders;
            if (client != null) return client.Riders;
            return Array.Empty<RiderSnapshot>();
        }
        private byte OwnId() { return host != null ? (byte)1 : client?.PlayerId ?? (byte)0; }
        private MopedState OwnState() { return host != null ? host.LocalState : client?.Predicted ?? MopedSimulation.Spawn(0); }
        private MopedView EnsureView(RiderSnapshot rider)
        {
            if (views.TryGetValue(rider.Id, out var view)) return view;
            view = MakeMoped(rider.Id); views.Add(rider.Id, view);
            view.Root.position = new Vector3(rider.State.X, 0, rider.State.Z);
            view.Root.rotation = Quaternion.Euler(0, rider.State.Yaw * Mathf.Rad2Deg, 0);
            view.LastYaw = rider.State.Yaw * Mathf.Rad2Deg;
            return view;
        }
        private void PushVisualFrame(uint tick, IReadOnlyList<RiderSnapshot> riders, double now)
        {
            foreach (var rider in riders) EnsureView(rider).Buffer.Add(tick, rider.State, now);
        }
        private void ReconcileVisuals(MopedState before, MopedState after, double now)
        {
            if (!localPoseReady || !prediction) return;
            var delta = new Vector3(after.X - before.X, 0, after.Z - before.Z);
            var yawDelta = Mathf.DeltaAngle(before.Yaw * Mathf.Rad2Deg, after.Yaw * Mathf.Rad2Deg) * Mathf.Deg2Rad;
            previousLocal.X += delta.x; previousLocal.Z += delta.z; previousLocal.Yaw += yawDelta;
            currentLocal = after;
            // Correct simulation immediately, then fade the visual offset instead of teleporting the camera.
            if (delta.sqrMagnitude < 100) correctionOffset -= delta;
            else correctionOffset = Vector3.zero;
        }
        private void UpdateViews()
        {
            var riders = CurrentRiders();
            foreach (var key in views.Keys.ToArray())
                if (!riders.Any(r => r.Id == key)) { Destroy(views[key].Root.gameObject); views.Remove(key); }
            Transform follow = null;
            foreach (var rider in riders)
            {
                var view = EnsureView(rider);
                var own = rider.Id == OwnId();
                var state = own && (host != null || prediction) && localPoseReady
                    ? VisualStateBuffer.Interpolate(previousLocal, currentLocal, accumulator / MopedSimulation.TickSeconds)
                    : view.Buffer.HasSamples ? view.Buffer.Evaluate(Time.realtimeSinceStartupAsDouble) : rider.State;
                var point = new Vector3(state.X, 0, state.Z) + (own && prediction ? correctionOffset : Vector3.zero);
                view.Root.SetPositionAndRotation(point, Quaternion.Euler(0, state.Yaw * Mathf.Rad2Deg, 0));
                view.Flame.SetActive((own ? OwnState() : state).BoostTicks > 0);
                var yaw = state.Yaw * Mathf.Rad2Deg;
                var turnRate = Mathf.DeltaAngle(view.LastYaw, yaw) / Mathf.Max(.001f, Time.unscaledDeltaTime);
                view.LastYaw = yaw;
                var lean = -Mathf.Clamp(turnRate * .07f, -9, 9) * Mathf.Clamp01(state.Speed / 5);
                view.Body.localRotation = Quaternion.Slerp(view.Body.localRotation, Quaternion.Euler(0, 0, lean), 1 - Mathf.Exp(-10 * Time.unscaledDeltaTime));
                if (own) follow = view.Root;
            }
            if (follow != null)
            {
                var target = follow.position - follow.forward * 9 + Vector3.up * 6;
                if (!cameraReady)
                {
                    chaseCamera.transform.position = target; cameraVelocity = Vector3.zero; cameraReady = true;
                }
                else chaseCamera.transform.position = Vector3.SmoothDamp(chaseCamera.transform.position, target, ref cameraVelocity, .12f, 100, Time.unscaledDeltaTime);
                var look = follow.position + follow.forward * 4 + Vector3.up;
                var rotation = Quaternion.LookRotation(look - chaseCamera.transform.position);
                chaseCamera.transform.rotation = Quaternion.Slerp(chaseCamera.transform.rotation, rotation, 1 - Mathf.Exp(-14 * Time.unscaledDeltaTime));
            }
            if (client != null && client.Connected && showGhost)
            {
                if (serverGhost == null)
                {
                    serverGhost = new GameObject("Авторитетная позиция сервера").transform;
                    Primitive(PrimitiveType.Cube, "Server marker", serverGhost, new Vector3(0,.12f,0), new Vector3(1.5f,.04f,2.4f), Material(new Color(1,.78f,.24f)));
                }
                serverGhost.gameObject.SetActive(true);
                serverGhost.SetPositionAndRotation(new Vector3(client.Authoritative.X, 0, client.Authoritative.Z), Quaternion.Euler(0, client.Authoritative.Yaw * Mathf.Rad2Deg, 0));
            }
            else if (serverGhost != null) serverGhost.gameObject.SetActive(false);
        }
        private void Log(string message)
        {
            messages.Enqueue(message); if (messages.Count > 5) messages.Dequeue(); Debug.Log("VZ " + message);
        }
        private void EnsureStyles()
        {
            if (stylesReady) return;
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            title = new GUIStyle(GUI.skin.label) { font = font, fontSize = 42, fontStyle = FontStyle.Bold };
            title.normal.textColor = accent;
            label = new GUIStyle(GUI.skin.label) { font = font, fontSize = 17 };
            label.normal.textColor = new Color(.92f,.95f,.97f);
            small = new GUIStyle(label) { fontSize = 13, wordWrap = true };
            small.normal.textColor = new Color(.65f,.73f,.77f);
            button = new GUIStyle(GUI.skin.button) { font = font, fontSize = 15, padding = new RectOffset(10,10,8,8) };
            panelTexture = new Texture2D(1,1); panelTexture.SetPixel(0,0,new Color(.035f,.065f,.08f,.78f)); panelTexture.Apply();
            box = new GUIStyle(GUI.skin.box) { normal = { background = panelTexture }, padding = new RectOffset(20,20,16,16) };
            speedText = new GUIStyle(label) { fontSize = 34, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            statText = new GUIStyle(label) { fontSize = 22, alignment = TextAnchor.MiddleCenter };
            centeredSmall = new GUIStyle(small) { alignment = TextAnchor.MiddleCenter };
            stylesReady = true;
        }
        private void OnGUI()
        {
            EnsureStyles();
            var scale = Mathf.Max(.3f, Mathf.Min(Screen.width / 1280f, Screen.height / 800f));
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, Vector3.one * scale);
            var width = Screen.width / scale; var height = Screen.height / scale;
            if(securityPanel) {DrawSecurityLab(width,height);return;}
            if(replicationPanel) {DrawReplicationLab(width,height);return;}
            if (!Running)
            {
                GUILayout.BeginArea(new Rect(36,36,420,620), box);
                GUILayout.Label("ВЖИК", title);
                GUILayout.Label("Гонка на мопедах · без финишного лимита", small);
                GUILayout.Space(26);
                GUILayout.Label("Адрес сервера", small); address = GUILayout.TextField(address, GUILayout.Height(32));
                GUILayout.Label("Порт", small); portText = GUILayout.TextField(portText, GUILayout.Height(32));
                GUILayout.Space(16);
                if (GUILayout.Button("Создать гонку", button)) StartHost();
                if (GUILayout.Button("Подключиться", button)) StartClient();
                GUILayout.Space(8);
                if (GUILayout.Button("Практика 5 · сравнить трафик", button)) OpenReplicationLab(false);
                if (GUILayout.Button("Практика 6 · проверить защиту", button)) OpenSecurityLab();
                GUILayout.Space(18);
                GUILayout.Label("W / ↑ — газ    S / ↓ — тормоз\nA D / ← → — поворот\nПробел / Shift — нитро\nTab — меню", label);
                GUILayout.Space(16);
                GUILayout.Label("На одном компьютере: 127.0.0.1.\nИз другого места: IP сервера в общей VPN-сети.", small);
                if (error.Length > 0) GUILayout.Label(error, small);
                GUILayout.EndArea();
                return;
            }
            var state = OwnState();
            var confirmed = client != null ? client.Authoritative : state;
            var lap = confirmed.Laps == ulong.MaxValue ? confirmed.Laps : confirmed.Laps + 1;
            var x = (width - 470) / 2; var y = height - 112;
            GUI.Box(new Rect(x,y,470,88), GUIContent.none, box);
            GUI.Label(new Rect(x+8,y+6,144,46), Mathf.RoundToInt(displayedSpeed).ToString(), speedText);
            GUI.Label(new Rect(x+8,y+51,144,23), "км/ч", centeredSmall);
            GUI.Label(new Rect(x+156,y+13,140,36), "Круг " + lap, statText);
            GUI.Label(new Rect(x+310,y+7,150,32), "Нитро " + Mathf.RoundToInt(displayedEnergy) + "%", statText);
            var bar = new Rect(x+320,y+47,130,5);
            GUI.color = new Color(.22f,.29f,.31f); GUI.DrawTexture(bar, Texture2D.whiteTexture);
            bar.width *= displayedEnergy / 100; GUI.color = accent; GUI.DrawTexture(bar, Texture2D.whiteTexture); GUI.color = Color.white;
            var recharge = state.BoostTicks > 0 ? "ускорение" : state.CooldownTicks > 0 ?
                "зарядка " + (state.CooldownTicks / 30f).ToString("F1") + " с" : "готово";
            GUI.Label(new Rect(x+310,y+55,150,22), recharge, centeredSmall);
            if (client != null && !client.Connected)
                GUI.Label(new Rect((width-600)/2,30,600,55), client.Status, centeredSmall);
            if (!settingsOpen) return;
            GUILayout.BeginArea(new Rect((width-440)/2,Mathf.Max(20,(height-650)/2),440,650), box);
            GUILayout.Label("Меню", new GUIStyle(label) { fontSize = 25, fontStyle = FontStyle.Bold });
            GUILayout.Label("Tab / Esc — вернуться в гонку", small);
            GUILayout.Space(15);
            if (client != null)
            {
                if (GUILayout.Button("P · Предсказание: " + (prediction ? "вкл" : "выкл"), button)) TogglePrediction();
                if (GUILayout.Button("N · " + ProfileName(), button)) { profile = (profile + 1) % 3; ApplyProfile(); }
                if (GUILayout.Button("R · Проверить коррекцию сервера", button)) client.ForceDesync();
                showGhost = GUILayout.Toggle(showGhost, "Показывать авторитетную позицию");
                GUILayout.Space(10);
                GUILayout.Label("RTT: " + client.RttMs.ToString("F0") + " мс  ·  Гонщиков: " + CurrentRiders().Count +
                    "\nКоррекций: " + client.Corrections + "  ·  последняя " + client.LastCorrection.ToString("F2") + " м" +
                    "\nНеподтверждённых вводов: " + client.PendingCount +
                    "\nОтклик нитро: " + client.LastNitroReactionMs.ToString("F0") + " мс", small);
            }
            else
            {
                GUILayout.Label("Вы создали гонку. Гонщиков: " + CurrentRiders().Count + "/4", label);
                GUILayout.Space(12);
                GUILayout.Label("Ваши адреса: " + networkAddresses + "\nПорт: " + portText, small);
                GUILayout.Label("Для друзей из другого места используйте адрес из общей VPN-сети. Либо внешний IP с доступным UDP-портом сервера.", small);
            }
            GUILayout.Space(8);
            GUILayout.Label("Практика 6 · " + (host!=null?host.Security:client.Security),small);
            GUILayout.Space(8);
            GUILayout.Label("Практика 5 · 80 сетевых объектов",label);
            GUILayout.Label((host!=null?"Отправлено сервером: ":"Получено клиентом: ")+replicationLiveRate.ToString("F2")+" КиБ/с",small);
            if(client!=null && GUILayout.Button("B · Репликация: "+(client.RequestedMode==ReplicationMode.Baseline?"без оптимизации":"оптимизирована"),button)) ToggleReplicationMode();
            if(GUILayout.Button("Локальный стенд ПР5 · выйти из гонки",button)) OpenReplicationLab(false);
            GUILayout.Space(8);
            foreach (var message in messages.TakeLast(2)) GUILayout.Label(message, small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Вернуться", button)) settingsOpen = false;
            if (GUILayout.Button("Выйти из гонки", button)) Disconnect();
            GUILayout.EndArea();
        }
        private void OnDestroy()
        {
            replicationBenchmark?.Dispose();
            ClearWorldVisuals();
            Disconnect(); if (panelTexture != null) Destroy(panelTexture);
        }
        private sealed class MopedView
        {
            public Transform Root, Body; public GameObject Flame;
            public float LastYaw;
            public readonly VisualStateBuffer Buffer = new VisualStateBuffer();
        }
        private MopedView MakeMoped(byte id)
        {
            var root = new GameObject("Мопед " + id).transform;
            var body = new GameObject("Кузов").transform; body.SetParent(root, false);
            var paint = Material(riderColors[id - 1]); var dark = Material(new Color(.055f,.075f,.09f));
            var metal = Material(new Color(.5f,.58f,.63f)); var tire = Material(new Color(.028f,.03f,.034f));
            Primitive(PrimitiveType.Cube,"Рама",body,new Vector3(0,.65f,0),new Vector3(.48f,.35f,1.55f),paint);
            Primitive(PrimitiveType.Cube,"Сиденье",body,new Vector3(0,.99f,-.24f),new Vector3(.54f,.17f,.84f),dark);
            Primitive(PrimitiveType.Cube,"Щиток",body,new Vector3(0,1.03f,.62f),new Vector3(.62f,.63f,.2f),paint);
            Primitive(PrimitiveType.Cube,"Фара",body,new Vector3(0,1.28f,.74f),new Vector3(.28f,.19f,.06f),Material(new Color(1,.97f,.73f)));
            Primitive(PrimitiveType.Cube,"Руль",body,new Vector3(0,1.43f,.58f),new Vector3(.98f,.09f,.12f),metal);
            foreach (var z in new[] { -.68f,.68f })
            {
                var wheel = Primitive(PrimitiveType.Cylinder,"Колесо",body,new Vector3(0,.39f,z),new Vector3(.76f,.13f,.76f),tire);
                wheel.transform.localRotation = Quaternion.Euler(0,0,90);
                var hub = Primitive(PrimitiveType.Cylinder,"Диск",body,new Vector3(0,.39f,z),new Vector3(.39f,.135f,.39f),metal);
                hub.transform.localRotation = Quaternion.Euler(0,0,90);
            }
            Primitive(PrimitiveType.Capsule,"Гонщик",body,new Vector3(0,1.39f,-.13f),new Vector3(.5f,.42f,.45f),dark);
            Primitive(PrimitiveType.Sphere,"Шлем",body,new Vector3(0,1.99f,.04f),new Vector3(.53f,.53f,.53f),paint);
            Primitive(PrimitiveType.Cube,"Визор",body,new Vector3(0,2,.27f),new Vector3(.4f,.16f,.1f),dark);
            var flame = Primitive(PrimitiveType.Sphere,"Нитро",body,new Vector3(.23f,.5f,-1.15f),new Vector3(.18f,.18f,.9f),Material(new Color(.1f,.75f,1)));
            flame.SetActive(false);
            return new MopedView { Root = root, Body = body, Flame = flame };
        }
        private Material Material(Color color)
        {
            var template = Resources.Load<Material>("MopedSurface");
            var material = template != null ? new Material(template) : new Material(Shader.Find("Standard"));
            material.color = color;
            material.SetFloat("_Glossiness", .15f); return material;
        }
        private GameObject Primitive(PrimitiveType type, string name, Transform parent, Vector3 position, Vector3 scale, Material material)
        {
            var obj = GameObject.CreatePrimitive(type); obj.name = name; obj.transform.SetParent(parent, false);
            obj.transform.localPosition = position; obj.transform.localScale = scale;
            obj.GetComponent<Renderer>().sharedMaterial = material;
            var collider = obj.GetComponent<Collider>(); if (collider != null) Destroy(collider);
            return obj;
        }
        private void BuildTrack()
        {
            foreach (var camera in FindObjectsByType<Camera>()) camera.gameObject.SetActive(false);
            var sceneRoot = new GameObject("Трасса Вжик").transform;
            var grass = Material(new Color(.18f,.29f,.23f)); var asphalt = Material(new Color(.13f,.17f,.18f));
            var white = Material(new Color(.86f,.89f,.8f)); var amber = Material(new Color(1,.65f,.25f));
            Primitive(PrimitiveType.Cube,"Ландшафт",sceneRoot,new Vector3(0,-.3f,0),new Vector3(150,.4f,150),grass);
            Primitive(PrimitiveType.Cube,"Асфальт",sceneRoot,new Vector3(0,-.04f,0),new Vector3(48,.14f,72),asphalt);
            Primitive(PrimitiveType.Cube,"Газон внутри трассы",sceneRoot,new Vector3(0,.04f,0),new Vector3(22,.3f,46),grass);
            for (int z = -29; z <= 29; z += 5)
                foreach (var x in new[] { -17.5f,17.5f })
                    Primitive(PrimitiveType.Cube,"Разметка",sceneRoot,new Vector3(x,.045f,z),new Vector3(.13f,.02f,2.2f),white);
            for (int x = -13; x <= 13; x += 5)
                foreach (var z in new[] { -29.5f,29.5f })
                    Primitive(PrimitiveType.Cube,"Разметка",sceneRoot,new Vector3(x,.045f,z),new Vector3(2.2f,.02f,.13f),white);
            for (int i = -24; i <= 24; i += 2)
                foreach (var z in new[] { -36f,36f })
                    Primitive(PrimitiveType.Cube,"Отбойник",sceneRoot,new Vector3(i,.3f,z),new Vector3(1.9f,.6f,.45f),i % 4 == 0 ? white : amber);
            for (int i = -34; i <= 34; i += 2)
                foreach (var x in new[] { -24f,24f })
                    Primitive(PrimitiveType.Cube,"Отбойник",sceneRoot,new Vector3(x,.3f,i),new Vector3(.45f,.6f,1.9f),i % 4 == 0 ? white : amber);
            for (int i = -22; i <= 22; i += 2)
                foreach (var x in new[] { -11f,11f })
                    Primitive(PrimitiveType.Cube,"Внутренний отбойник",sceneRoot,new Vector3(x,.25f,i),new Vector3(.3f,.5f,1.9f),white);
            for (int i = -10; i <= 10; i += 2)
                foreach (var z in new[] { -23f,23f })
                    Primitive(PrimitiveType.Cube,"Внутренний отбойник",sceneRoot,new Vector3(i,.25f,z),new Vector3(1.9f,.5f,.3f),white);
            for (int row = 0; row < 2; row++)
                for (int col = 0; col < 12; col++)
                    Primitive(PrimitiveType.Cube,"Стартовая линия",sceneRoot,new Vector3(-9 + row*.65f,.06f,-35.2f+col),new Vector3(.65f,.02f,1),
                        (row+col)%2==0 ? white : Material(Color.black));
            for (int i = 0; i < 4; i++)
            {
                MopedSimulation.CheckpointPosition(i,out var x,out var z);
                var marker = Primitive(PrimitiveType.Cylinder,"Чекпоинт " + (i+1),sceneRoot,new Vector3(x,.07f,z),new Vector3(3,.02f,3),Material(new Color(.17f,.51f,.44f)));
            }
            var random = new System.Random(42);
            var trunk = Material(new Color(.29f,.22f,.17f)); var leaves = Material(new Color(.12f,.26f,.21f));
            for (int i = 0; i < 30; i++)
            {
                var x = (float)(random.NextDouble()*100-50); var z = (float)(random.NextDouble()*110-55);
                if (Mathf.Abs(x) < 29 && Mathf.Abs(z) < 41) continue;
                Primitive(PrimitiveType.Cylinder,"Дерево",sceneRoot,new Vector3(x,1.5f,z),new Vector3(.6f,1.5f,.6f),trunk);
                Primitive(PrimitiveType.Sphere,"Крона",sceneRoot,new Vector3(x,4,z),new Vector3(4,5,4),leaves);
            }
            var sign = new GameObject("ВЖИК").AddComponent<TextMesh>();
            sign.text = "ВЖИК"; sign.fontSize = 90; sign.characterSize = .3f; sign.anchor = TextAnchor.MiddleCenter; sign.color = accent;
            sign.transform.position = new Vector3(0,2,-20); sign.transform.rotation = Quaternion.identity;
            var sun = new GameObject("Sun").AddComponent<Light>(); sun.type = LightType.Directional;
            sun.color = new Color(1,.91f,.78f); sun.intensity = 1.2f; sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(46,-32,0);
            RenderSettings.ambientLight = new Color(.56f,.62f,.65f);
            RenderSettings.fog = true; RenderSettings.fogColor = new Color(.49f,.62f,.65f); RenderSettings.fogMode = FogMode.Exponential; RenderSettings.fogDensity = .006f;
            chaseCamera = new GameObject("Камера гонщика").AddComponent<Camera>();
            chaseCamera.transform.position = new Vector3(27,33,-43); chaseCamera.transform.LookAt(Vector3.zero);
            chaseCamera.clearFlags = CameraClearFlags.SolidColor; chaseCamera.backgroundColor = RenderSettings.fogColor;
            chaseCamera.fieldOfView = 64; chaseCamera.farClipPlane = 220;
        }
    }
}
