using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace PeripeteiaWingsuit
{

    public enum VisualPreset { Normal, Custom }
    public enum FlightPreset { Standard, Floaty, Custom }
    public enum DamagePreset { Newbie, Relaxed, Normal, Harsh, Custom }

    [BepInPlugin("peripeteia.wingsuit", "Literal Bird Wings", "1.0.0")]
    public class Plugin : BasePlugin
    {
        internal static ManualLogSource Logger;
        internal static ConfigEntry<KeyCode> Key;
        internal static ConfigEntry<float> StartSpeed, MaxSpeed, StallSpeed, DiveAccel, DiveCurve, Drag, GlideLoss, Sink, TurnRate, SafeImpact, LethalImpact, WindVolume, FlareBrake, SafeSpeed, Shake, GroundSoftness, WindStart, WindFull, HitboxHeight, FloorDamage, WallDamage, CloseLoss, LedgeReach, WingScale, WingTime, GrabKmh, BankAngle;
        internal static ConfigEntry<bool> ShowWings, ShowIcon, LimbDamage, ShowGun, ShowScreenIcon;
        internal static ConfigEntry<DamagePreset> Preset;
        internal static ConfigEntry<FlightPreset> Flying;
        static bool writing;

        // Picking a preset writes its numbers into the sliders; moving a slider switches the preset to Custom.
        static void Link<T>(ConfigEntry<T> preset, T custom, ConfigEntry<float>[] sliders, Func<T, float[]> values, ConfigEntry<string> store)
        {
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            void Keep() => store.Value = string.Join(";", Array.ConvertAll(sliders, s => s.Value.ToString("R", invariant)));
            void Recall()
            {
                var parts = store.Value.Split(';');
                if (parts.Length != sliders.Length) return;
                writing = true;
                for (int i = 0; i < sliders.Length; i++)
                    if (float.TryParse(parts[i], System.Globalization.NumberStyles.Float, invariant, out var number)) sliders[i].Value = number;
                writing = false;
            }
            void Write()
            {
                var numbers = values(preset.Value);
                if (numbers == null) return;
                writing = true;
                for (int i = 0; i < sliders.Length; i++) sliders[i].Value = numbers[i];
                writing = false;
            }
            if (preset.Value.Equals(custom)) Keep(); else Write();
            preset.SettingChanged += (_, _) => { if (writing) return; if (preset.Value.Equals(custom)) Recall(); else Write(); };
            foreach (var slider in sliders) slider.SettingChanged += (_, _) =>
            {
                if (writing) return;
                writing = true; // switching to Custom here must not bring back the old values
                preset.Value = custom;
                writing = false;
                Keep();
            };
        }
        internal static float Max => MaxSpeed.Value;
        internal static float Stall => StallSpeed.Value;
        internal static float Dive => DiveAccel.Value;
        internal static float AirDrag => Drag.Value;
        internal static float SinkSpeed => Sink.Value;
        internal static float Turning => TurnRate.Value;
        internal static ConfigEntry<bool> DebugLog, ShowHud, FallDamage, Pose, LedgeAssist, FirstPose;
        internal static ConfigEntry<float> WingSweep;

        internal static ConfigEntry<bool> CameraSwitch;

        public override void Load()
        {
            Logger = Log;
            Key = Config.Bind("Controls", "ToggleKey", KeyCode.G, "Open/close the wingsuit in mid-air");
            CameraSwitch = Config.Bind("Controls", "CameraSwitch (EXPERIMENTAL)", false, "EXPERIMENTAL: switch first/third person with the mouse wheel while flying. Hands and weapon may clip into the camera");
            Flying = Config.Bind("Flight", "Preset", FlightPreset.Standard, "Standard is fast. Floaty is slower, with a lower stall speed. Picking one sets the sliders; moving a slider switches to Custom");
            StartSpeed = Config.Bind("Flight", "StartSpeed", 3f, new ConfigDescription("Minimum speed when opening (m/s)", new AcceptableValueRange<float>(0f, 30f)));
            MaxSpeed = Config.Bind("Flight", "MaxSpeed", 120f, new ConfigDescription("Top speed (m/s)", new AcceptableValueRange<float>(20f, 150f)));
            StallSpeed = Config.Bind("Flight", "StallSpeed", 10f, new ConfigDescription("Below this you lose lift and fall (m/s)", new AcceptableValueRange<float>(3f, 30f)));
            DiveAccel = Config.Bind("Flight", "DiveAcceleration", 11f, new ConfigDescription("How fast speed builds in a vertical dive", new AcceptableValueRange<float>(1f, 30f)));
            DiveCurve = Config.Bind("Flight", "DiveCurve", 1.7f, new ConfigDescription("Higher = shallow dives build little speed, steep dives much more", new AcceptableValueRange<float>(1f, 3f)));
            Drag = Config.Bind("Flight", "Drag", 0.001f, new ConfigDescription("Air resistance at high speed", new AcceptableValueRange<float>(0f, 0.02f)));
            GlideLoss = Config.Bind("Flight", "GlideLoss", 0.8f, new ConfigDescription("Speed lost per second while gliding", new AcceptableValueRange<float>(0f, 5f)));
            Sink = Config.Bind("Flight", "SinkRate", 1.5f, new ConfigDescription("Constant downward drift (m/s)", new AcceptableValueRange<float>(0f, 10f)));
            TurnRate = Config.Bind("Flight", "TurnRate", 90f, new ConfigDescription("How fast you turn towards the camera (degrees/s)", new AcceptableValueRange<float>(20f, 180f)));
            FallDamage = Config.Bind("Damage", "Enabled", true, "Crashing hurts");
            SafeImpact = Config.Bind("Damage", "SafeImpactSpeed", 12f, new ConfigDescription("Speed straight into a surface that does no damage (m/s)", new AcceptableValueRange<float>(3f, 30f)));
            LethalImpact = Config.Bind("Damage", "LethalImpactSpeed", 38f, new ConfigDescription("Impact that costs all your health (m/s)", new AcceptableValueRange<float>(15f, 120f)));
            SafeSpeed = Config.Bind("Damage", "SafeTouchdownSpeed", 22f, new ConfigDescription("Touching anything faster than this hurts, even at a shallow angle (m/s)", new AcceptableValueRange<float>(8f, 80f)));
            GroundSoftness = Config.Bind("Damage", "GroundForgiveness", 1.45f, new ConfigDescription("Higher = floors hurt less than walls", new AcceptableValueRange<float>(1f, 3f)));
            Preset = Config.Bind("Damage", "Preset", DamagePreset.Normal, "How harsh crashes are. Picking one sets the four speed sliders; moving one switches to Custom");
            FloorDamage = Config.Bind("Damage", "FloorDamageMultiplier", 1f, new ConfigDescription("Health lost when hitting floors (0 = none)", new AcceptableValueRange<float>(0f, 3f)));
            WallDamage = Config.Bind("Damage", "WallDamageMultiplier", 1f, new ConfigDescription("Health lost when hitting walls (0 = none)", new AcceptableValueRange<float>(0f, 3f)));
            CloseLoss = Config.Bind("Flight", "CloseSpeedLoss", 1f, new ConfigDescription("Speed lost when closing the wings (m/s)", new AcceptableValueRange<float>(0f, 10f)));
            GrabKmh = Config.Bind("Flight", "LedgeGrabSpeedKmh", 150f, new ConfigDescription("Grabbing a ledge cancels all crash damage up to this speed (km/h)", new AcceptableValueRange<float>(50f, 500f)));
            LimbDamage = Config.Bind("Damage", "LimbDamage", true, "Crashes injure legs, arms, torso or head as well as health");
            ShowGun = Config.Bind("Visuals", "ShowWeaponInThirdPerson", true, "Keep the weapon visible in her hand while flying in third person (animation is unfinished)");
            ShowScreenIcon = Config.Bind("Visuals", "ShowScreenIcon", true, "Wings picture at the top right while flying");
            LedgeReach = Config.Bind("Flight", "LedgeReach", 0.7f, new ConfigDescription("How far above your head a ledge can be caught (metres)", new AcceptableValueRange<float>(0.2f, 2f)));
            ShowWings = Config.Bind("Visuals", "ShowWings", true, "Show the wings in third person");
            ConfigEntry<float> Slider(string section, string name, float value, float min, float max, string text) =>
                Config.Bind(section, name, value, new ConfigDescription(text, new AcceptableValueRange<float>(min, max)));
            BankAngle = Slider("Visuals", "TurnLean", 30f, 0f, 60f, "How far she leans into turns (degrees)");
            WingScale = Config.Bind("Visuals", "WingSize", 1f, new ConfigDescription("Spread wing size; 1 reaches her hands", new AcceptableValueRange<float>(0.5f, 2f)));
            WingTime = Config.Bind("Visuals", "WingOpenSeconds", 0.3f, new ConfigDescription("How long opening and closing the wings takes", new AcceptableValueRange<float>(0.05f, 1f)));
            ShowIcon = Config.Bind("Visuals", "ShowImplantIcon", true, "Wings picture next to the default implants");
            ShowHud = Config.Bind("Debug", "ShowFlightHud", false, "Speed, height and angle on screen");
            WindVolume = Config.Bind("Sound", "WindVolume", 0.35f, new ConfigDescription("Wind loudness at top speed", new AcceptableValueRange<float>(0f, 1f)));
            WindFull = Config.Bind("Sound", "WindFullKmh", 220f, new ConfigDescription("Wind reaches full volume at this speed (km/h)", new AcceptableValueRange<float>(100f, 400f)));
            WindStart = Config.Bind("Sound", "WindStartKmh", 50f, new ConfigDescription("Wind is silent below this speed (km/h)", new AcceptableValueRange<float>(20f, 100f)));
            HitboxHeight = Config.Bind("Visuals", "FlyingHitboxHeight", 0.5f, new ConfigDescription("Flying hitbox height compared to standing", new AcceptableValueRange<float>(0.2f, 1f)));
            Shake = Config.Bind("Visuals", "CameraShake", 1f, new ConfigDescription("Camera shake strength", new AcceptableValueRange<float>(0f, 3f)));
            FlareBrake = Config.Bind("Flight", "FlareBrake", 0.7f, new ConfigDescription("How hard pulling up slows you down", new AcceptableValueRange<float>(0f, 3f)));
            Pose = Config.Bind("Visuals", "FlyingPose", true, "Lie down and use a smaller hitbox while flying");
            DebugLog = Config.Bind("Debug", "Log", false, "Write detailed flight data to the log. Turn on before reporting a bug");
            LedgeAssist = Config.Bind("Flight", "LedgeAssist", true, "Grab or climb ledges you fly into");
            WingSweep = Slider("Visuals", "WingSweepAngle", 35f, 0f, 60f, "How far back the spread wings angle (degrees)");
            FirstPose = Config.Bind("Visuals", "FlyingPoseFirstPerson", true, "Use the flying pose and shadow in first person too. Turn off if weapons look wrong");
            Link(Flying, FlightPreset.Custom, new[] { MaxSpeed, StallSpeed, DiveAccel, Drag, Sink, TurnRate }, p =>
                p == FlightPreset.Standard ? new[] { 120f, 10f, 11f, 0.001f, 1.5f, 90f } :
                p == FlightPreset.Floaty ? new[] { 100f, 7f, 8f, 0.006f, 1.5f, 90f } : null,
                Config.Bind("Custom", "Flight", "", "Your saved Custom flight values (managed by the mod)"));
            Link(Preset, DamagePreset.Custom, new[] { SafeImpact, LethalImpact, SafeSpeed, GroundSoftness }, p =>
                p == DamagePreset.Newbie ? new[] { 25f, 100f, 75f, 2.2f } :
                p == DamagePreset.Relaxed ? new[] { 12f, 45f, 32f, 1.7f } :
                p == DamagePreset.Normal ? new[] { 12f, 38f, 22f, 1.45f } :
                p == DamagePreset.Harsh ? new[] { 6f, 24f, 18f, 1.15f } : null,
                Config.Bind("Custom", "Damage", "", "Your saved Custom damage values (managed by the mod)"));
            var visual = new System.Collections.Generic.List<ConfigEntry<float>>();
            foreach (var definition in Config.Keys)
                if (definition.Section == "Visuals" && Config[definition] is ConfigEntry<float> entry) visual.Add(entry);
            var looks = Config.Bind("Visuals", "Preset", VisualPreset.Normal, "Normal is the intended look. Moving a visual slider switches to Custom, which is remembered");
            // Sliders changed before this preset existed are kept as Custom.
            if (looks.Value == VisualPreset.Normal && visual.Exists(v => v.Value != (float)v.DefaultValue)) looks.Value = VisualPreset.Custom;
            Link(looks, VisualPreset.Custom, visual.ToArray(),
                p => p == VisualPreset.Normal ? visual.ConvertAll(v => (float)v.DefaultValue).ToArray() : null,
                Config.Bind("Custom", "Visuals", "", "Your saved Custom visual values (managed by the mod)"));
            AddComponent<WingsuitBehaviour>();
            Log.LogInfo($"Literal Bird Wings 1.0.0 loaded - press {Key.Value} in mid-air.");
        }
    }

    internal static class Flight
    {
        static PlayerMovement player;
        static bool open;
        static Vector3 dir, lastPos, velocity;
        static float savedHeight, savedRadius, lastFall, windSpeed, gameAlong;
        static bool shrunk, carrying;
        static Vector3 momentum, carryVelocity;
                static float speed, fall, nextLog, nextSearch;

        static string State(PlayerMovement p) =>
            $"inAir={p.IsInAir} onGround={p.IsOnGround} ccGrounded={p.attachedCC.isGrounded} canMove={p.canMove} airTime={p.airTime:F2} " +
            $"vSpeed={p.vSpeed.y:F2} vSpeedVal={p.vSpeedVal:F2} ownVelY={p.ownVelocityY:F2} y={p.transform.position.y:F1}";

        static void Log(string text) { if (Plugin.DebugLog.Value) Plugin.Logger.LogInfo(text); }

        internal static void Frame()
        {
            // The player is destroyed and recreated when levels or saves load.
            if (player == null)
            {
                open = false;
                shrunk = false;
                carrying = false;
                climbing = false;
                Wings.Hide();
                Shake.Forget();
                Pose.Forget();
                Wind.Stop();
                if (Time.unscaledTime < nextSearch) return;
                nextSearch = Time.unscaledTime + 1f;
                player = UnityEngine.Object.FindObjectOfType<PlayerMovement>();
                if (player == null) return;
            }

            var p = player;
            var cc = p.attachedCC;
            var cam = p.cameraTransform;
            if (climbing && cc != null) { Climb(p, cc); return; }
            if (grabWatch > 0f)
            {
                WatchGrab(p);
                if (climbing) return;
            }
            if (cc == null || cam == null || !cc.enabled) { Close("player unavailable"); return; }
            if (Time.deltaTime <= 0f) return;
            bool pressed = Input.GetKeyDown(Plugin.Key.Value);

            if (!open)
            {
                if (carrying) Carry(p, cc);
                if (!pressed) return;
                Log("key pressed: " + State(p));
                if (p.enabled && p.canMove && !cc.isGrounded && (!p.IsOnGround || p.airTime > 0.1f)) Open(p, cam);
                return;
            }

            if (pressed) { Close("key"); return; }
            // Something else moved the player: a quickload or teleport.
            if ((p.transform.position - lastPos).sqrMagnitude > 9f) { Close("teleport or load"); return; }
            p.enabled = false;

            if (Time.unscaledTime - openedAt < 5f && Time.unscaledDeltaTime > 0.3f) Log($"slow frame after opening: {Time.unscaledDeltaTime:F2} s");
            float dt = Time.deltaTime;
            // lift: 1 at or above stall speed, close to 0 when nearly stopped.
            float lift = Mathf.Clamp01(speed / Plugin.Stall);
            lift *= lift;

            // Pointing the nose down always works; pulling up needs speed.
            var look = cam.forward;
            var heading = new Vector3(dir.x, 0f, dir.z);
            float turn = Plugin.Turning * Mathf.Deg2Rad * (look.y < dir.y ? 1f : lift);
            dir = Vector3.RotateTowards(dir, look, turn * dt, 0f);
            dir = Vector3.RotateTowards(dir, Vector3.down, (1f - lift) * 1.8f * dt, 0f).normalized;

            var turned = new Vector3(dir.x, 0f, dir.z);
            float rate = heading.sqrMagnitude > 0.01f && turned.sqrMagnitude > 0.01f ? Vector3.SignedAngle(heading, turned, Vector3.up) / dt : 0f;
            Bank = Mathf.Lerp(Bank, Mathf.Clamp(rate / 70f, -1f, 1f) * Plugin.BankAngle.Value, 1f - Mathf.Exp(-4f * dt));

            if (dir.y < 0f) speed += Mathf.Pow(-dir.y, Plugin.DiveCurve.Value) * Plugin.Dive * dt;
            else speed -= dir.y * 14f * dt;
            speed -= (Plugin.GlideLoss.Value + Plugin.AirDrag * speed * speed) * dt;
            if (dir.y > 0f) speed -= dir.y * speed * Plugin.FlareBrake.Value * dt;
            speed = Mathf.Clamp(speed, 0f, Plugin.Max);

            // Without lift gravity takes over; a dive turns that fall back into speed.
            if (lift < 1f) fall = Mathf.Min(fall + 9.81f * (1f - lift) * dt, 50f);
            else fall = Mathf.MoveTowards(fall, 0f, 8f * dt);
            if (dir.y < 0f)
            {
                float regained = fall * -dir.y * Mathf.Min(1f, 1.5f * dt);
                fall -= regained;
                speed = Mathf.Min(speed + regained, Plugin.Max);
            }

            velocity = dir * speed + Vector3.down * (Plugin.SinkSpeed + fall);
            if (HitWater(p, cc, velocity, dt)) return;
            var before = p.transform.position;
            bool seen = SurfaceImpact(p, cc, velocity, dt, out float ahead, out bool floor);
            var flags = cc.Move(velocity * dt);
            lastPos = p.transform.position;
            ResetFall(p);

            if (Time.time >= nextLog) { nextLog = Time.time + 0.5f; Log($"gliding: speed={speed:F1} fall={fall:F1} dirY={dir.y:F2} y={lastPos.y:F1}"); }

            if ((flags & (CollisionFlags.Below | CollisionFlags.Sides | CollisionFlags.Above)) != 0)
            {
                var struck = velocity;
                var lost = (struck - (lastPos - before) / dt).magnitude;
                float into = seen ? ahead : Guess(flags, struck, lost);
                bool wall = (flags & CollisionFlags.Below) == 0;
                Close(wall ? "hit something" : "landed");
                if (wall && TryLedge(p, cc, struck)) return;
                Damage(p, into, struck.magnitude, !wall || (seen && floor));
            }
        }

        internal static float Bank;
        static float openedAt;

        static readonly System.Collections.Generic.HashSet<string> triggers = new System.Collections.Generic.HashSet<string>();

        // Water can be an area you pass into rather than something solid, so look for it ahead.
        static bool HitWater(PlayerMovement p, CharacterController cc, Vector3 v, float dt)
        {
            float total = v.magnitude;
            if (total < 0.1f) return false;
            if (!Physics.Raycast(p.transform.position + cc.center, v / total, out RaycastHit hit, total * dt + cc.height * 0.5f, ~0, QueryTriggerInteraction.Collide)) return false;
            var area = hit.collider;
            if (area == null || !area.isTrigger) return false;
            var parent = area.transform.parent;
            string name = area.name + " / " + (parent != null ? parent.name : "-");
            bool water = area.GetComponentInParent<waterlmao>() != null || name.ToLowerInvariant().Contains("water");
            if (triggers.Add(name)) Log($"flew into area '{name}' layer {area.gameObject.layer} water={water}");
            if (!water) return false;
            Close("water");
            Damage(p, Mathf.Clamp(-v.y, 0f, total), total, true);
            return true;
        }

        static bool climbing;
        static float grabWatch;
        static bool pullingUp;
        static Vector3 ledgeTop, hangPoint;
        static Vector3 climbFrom, climbTo;
        static float climbTime;

        // Flying into a wall just below its top edge puts you on top, if there is room.
        static bool TryLedge(PlayerMovement p, CharacterController cc, Vector3 v)
        {
            float reach = Plugin.LedgeReach.Value;
            var ahead = new Vector3(v.x, 0f, v.z);
            if (!Plugin.LedgeAssist.Value || ahead.magnitude < 1f || v.magnitude > Plugin.GrabKmh.Value / 3.6f) return false;
            ahead.Normalize();
            int layers = p.jumpLayers.value;
            var center = p.transform.position + cc.center;
            float half = cc.height * 0.5f, radius = cc.radius;
            var above = center + ahead * (radius + 0.35f) + Vector3.up * (half + reach);
            if (!Physics.Raycast(above, Vector3.down, out RaycastHit top, cc.height + reach, layers)) return false;
            if (top.normal.y < 0.7f || top.point.y < center.y - half + 0.3f) return false;
            // Nothing may block the way up, and you must fit on top.
            if (Physics.Raycast(center, Vector3.up, top.point.y - center.y + half, layers)) return false;
            var low = top.point + Vector3.up * (radius + 0.08f);
            if (Physics.CheckCapsule(low, low + Vector3.up * Mathf.Max(0f, cc.height - radius * 2f), radius * 0.9f, layers)) return false;
            float over = top.point.y - center.y - half;
            climbFrom = p.transform.position;
            ledgeTop = top.point + Vector3.up * (half + 0.08f) - cc.center;
            if (over < -0.6f)
            {
                Log($"ledge: edge {over:F2} from head, pulling up");
                StartClimb(p, ledgeTop, true);
            }
            else
            {
                Log($"ledge: edge {over:F2} from head, trying the game's grab");
                // Head just under the edge, without moving onto it.
                StartClimb(p, new Vector3(climbFrom.x, top.point.y - 0.15f - half - cc.center.y, climbFrom.z), false);
            }
            return true;
        }

        static void StartClimb(PlayerMovement p, Vector3 target, bool pull)
        {
            climbing = true;
            pullingUp = pull;
            grabWatch = 0f;
            climbTime = 0f;
            climbFrom = p.transform.position;
            climbTo = target;
            lastPos = climbFrom;
            p.enabled = false;
        }

        // After being lined up with an edge: let the game grab it, and pull up if she starts to drop instead.
        static void WatchGrab(PlayerMovement p)
        {
            grabWatch -= Time.deltaTime;
            var pos = p.transform.position;
            if (p.LedgeGrab) { grabWatch = 0f; Log("ledge: the game grabbed it"); return; }
            var away = pos - hangPoint;
            if (open || new Vector2(away.x, away.z).magnitude > 1f) { grabWatch = 0f; return; }
            if (away.y < -0.35f)
            {
                Log("ledge: the game did not grab, pulling up");
                StartClimb(p, ledgeTop, true);
                return;
            }
            ResetFall(p);
        }

        static void Climb(PlayerMovement p, CharacterController cc)
        {
            // Stop if something else moved the player (quickload, teleport).
            if ((p.transform.position - lastPos).sqrMagnitude > 4f) { climbing = false; cc.enabled = true; p.enabled = true; return; }
            climbTime += Time.deltaTime / (pullingUp ? 0.35f : 0.12f);
            float t = Mathf.Clamp01(climbTime);
            // Mostly up first, then over the edge.
            var next = Vector3.Lerp(climbFrom, climbTo, pullingUp ? Mathf.SmoothStep(0f, 1f, (t - 0.35f) / 0.65f) : t);
            next.y = Mathf.Lerp(climbFrom.y, climbTo.y, Mathf.Sin(Mathf.Clamp01(pullingUp ? t / 0.7f : t) * Mathf.PI * 0.5f));
            cc.enabled = false;
            p.transform.position = next;
            cc.enabled = true;
            lastPos = next;
            ResetFall(p);
            if (t >= 1f)
            {
                climbing = false;
                p.vSpeed = Vector3.zero;
                p.enabled = true;
                if (!pullingUp) { grabWatch = 1.5f; hangPoint = climbTo; }
            }
        }

        static Vector3 hitVelocity;

        // Speed straight into the surface ahead, from the angle of that surface.
        static bool SurfaceImpact(PlayerMovement p, CharacterController cc, Vector3 v, float dt, out float into, out bool floor)
        {
            into = 0f;
            floor = false;
            float total = v.magnitude;
            hitVelocity = v;
            if (total < 0.1f) return false;
            var center = p.transform.position + cc.center;
            if (!Physics.Raycast(center, v / total, out RaycastHit hit, total * dt + 1.5f, p.jumpLayers.value)) return false;
            floor = hit.normal.y > 0.7f;
            into = Mathf.Clamp(-Vector3.Dot(v, hit.normal), 0f, total);
            return true;
        }

        static float Guess(CollisionFlags flags, Vector3 v, float lost)
        {
            if ((flags & CollisionFlags.Below) != 0) return Mathf.Max(0f, -v.y);
            float flat = new Vector3(v.x, 0f, v.z).magnitude;
            return Mathf.Clamp(lost, flat * 0.25f, v.magnitude);
        }

        // After closing in mid-air the forward speed carries on until you touch something.
        static void Carry(PlayerMovement p, CharacterController cc)
        {
            float dt = Time.deltaTime;
            var pos = p.transform.position;
            if (!p.enabled || (pos - lastPos).magnitude > 4f + carryVelocity.magnitude * dt * 3f) { carrying = false; return; }
            float vy = p.vSpeed.y;
            // Gravity only makes a fall faster, so a sudden loss of it near the ground is a touchdown.
            bool stopped = vy - lastFall > 4f &&
                Physics.Raycast(pos + cc.center, Vector3.down, cc.height * 0.5f + 1f, p.jumpLayers.value);
            if (cc.isGrounded || stopped)
            {
                float down = Mathf.Max(0f, -lastFall);
                carryVelocity = momentum + Vector3.down * down;
                EndCarry(p, down, true);
                return;
            }
            lastFall = Mathf.Min(0f, vy);

            var v = momentum + Vector3.up * p.vSpeed.y;
            bool seen = SurfaceImpact(p, cc, v, dt, out float ahead, out bool floor);
            // She caught something: the game's own grab took over, so nothing hurts.
            if (p.LedgeGrab) { carrying = false; Log("grabbed, no damage"); return; }
            // The game still moves the player too; only add what it does not already cover.
            float size = momentum.magnitude;
            var heading = size > 0.01f ? momentum / size : Vector3.zero;
            float own = Mathf.Max(0f, Vector3.Dot(pos - lastPos, heading) / dt);
            gameAlong = Mathf.Lerp(gameAlong, own, 1f - Mathf.Exp(-12f * dt));
            var flags = cc.Move(heading * (Mathf.Max(0f, size - gameAlong) * dt));
            carryVelocity = v;
            lastPos = p.transform.position;
            // Our own impact damage replaces the game's fall damage while momentum lasts.
            p.possibleDamage = 0f;
            p.verticalDistanceTraveled = 0f;
            p.startfallYPosition = lastPos.y;
            momentum *= Mathf.Exp(-0.12f * dt);

            if ((flags & CollisionFlags.Sides) != 0 && TryLedge(p, cc, v)) { carrying = false; return; }
            if ((flags & (CollisionFlags.Below | CollisionFlags.Sides)) != 0)
                EndCarry(p, seen ? ahead : Guess(flags, v, momentum.magnitude * 0.5f), (flags & CollisionFlags.Below) != 0 || (seen && floor));
        }

        static void EndCarry(PlayerMovement p, float into, bool floor)
        {
            carrying = false;
            float total = carryVelocity.magnitude;
            p.possibleDamage = 0f;
            p.startfallYPosition = p.transform.position.y;
            Damage(p, into, total, floor);
        }

        static (float safe, float lethal, float touchdown, float floor) Limits() =>
            (Plugin.SafeImpact.Value, Plugin.LethalImpact.Value, Plugin.SafeSpeed.Value, Plugin.GroundSoftness.Value);

        static float Severity(float into, float total, bool floor)
        {
            var limits = Limits();
            float soft = floor ? limits.floor : 1f;
            return into / soft + Mathf.Max(0f, total / soft - limits.touchdown) * 0.6f;
        }

        static void Damage(PlayerMovement p, float into, float total, bool floor)
        {
            var limits = Limits();
            float safe = limits.safe;
            float impact = Severity(into, total, floor);
            var hp = p.playerHP;
            Log($"impact {impact:F1} (into surface {into:F1}, speed {total:F1}, {(floor ? "floor" : "wall")})");
            if (!Plugin.FallDamage.Value || impact <= safe || hp == null || hp.HP <= 0) return;
            if (!p.CanTakeFallDamage()) { Log("safe zone, no damage"); return; }
            float part = Mathf.Clamp01((impact - safe) / Mathf.Max(1f, limits.lethal - safe));
            int damage = Mathf.CeilToInt(part * hp.maxHP * (floor ? Plugin.FloorDamage.Value : Plugin.WallDamage.Value));
            if (damage <= 0) return;
            int old = hp.HP;
            var limbs = hp.playerHP;
            string was = Limbs(limbs);
            if (!Plugin.LimbDamage.Value || !HurtLimbs(p, hp, limbs, damage, floor))
                hp.TakeDMG(false, damage, p.transform, false, false);
            Log($"limbs {was} -> {Limbs(limbs)}");
            Log($"damage {damage}: HP {old} -> {hp.HP} of {hp.maxHP}");
        }

        static string Limbs(PlayerHealth health)
        {
            var amounts = health != null ? health.HealthAmounts : null;
            if (amounts == null) return "?";
            var text = "";
            for (int i = 0; i < amounts.Length; i++) text += (i > 0 ? "/" : "") + amounts[i];
            return text;
        }

        // Floors hurt the legs only. Walls hurt the head, plus the arm that touched them,
        // or the body and both arms when hit head on.
        static bool HurtLimbs(PlayerMovement p, HealthScript hp, PlayerHealth health, int damage, bool floor)
        {
            if (health == null || health.head == null) return false;
            var parts = new System.Collections.Generic.List<(HitBox box, float share)> ();
            if (!floor) parts.Add((health.head, 0.2f));
            void Add(Il2CppReferenceArray<HitBox> boxes, float share) { if (boxes != null && boxes.Length > 0) parts.Add((boxes[0], share)); }
            if (floor) { Add(health.leftLeg, 0.5f); Add(health.rightLeg, 0.5f); }
            else
            {
                int side = TouchingSide(p);
                if (side != 0) { Add(side < 0 ? health.leftArm : health.rightArm, 0.6f); Add(health.torso, 0.2f); }
                else { Add(health.torso, 0.4f); Add(health.leftArm, 0.2f); Add(health.rightArm, 0.2f); }
            }
            int left = damage;
            var text = "limb hit:";
            // First part last, so it takes the rounding remainder.
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                var (box, share) = parts[i];
                if (box == null) continue;
                int amount = i == 0 ? left : Mathf.Min(left, Mathf.RoundToInt(damage * share));
                if (amount <= 0) continue;
                left -= amount;
                text += $" part {box.playerScriptHitboxRef} = {amount}";
                hp.TakeDMG(false, amount, p.transform, false, box.playerScriptHitboxRef, false);
            }
            Log(text);
            return true;
        }

        // -1 when a wall is against her left side, 1 for the right, 0 for head on.
        static int TouchingSide(PlayerMovement p)
        {
            var cc = p.attachedCC;
            var flat = new Vector3(hitVelocity.x, 0f, hitVelocity.z);
            if (cc == null || flat.sqrMagnitude < 0.1f) return 0;
            flat.Normalize();
            var right = Vector3.Cross(Vector3.up, flat);
            var center = p.transform.position + cc.center;
            float reach = cc.radius + 0.6f;
            if (Physics.Raycast(center, flat, cc.radius + 0.25f, p.jumpLayers.value)) return 0;
            bool r = Physics.Raycast(center, (right + flat * 0.4f).normalized, out RaycastHit a, reach, p.jumpLayers.value);
            bool l = Physics.Raycast(center, (flat * 0.4f - right).normalized, out RaycastHit b, reach, p.jumpLayers.value);
            if (r && (!l || a.distance < b.distance)) return 1;
            return l ? -1 : 0;
        }

        static void Open(PlayerMovement p, Transform cam)
        {
            // Read the current motion before the carry state is cleared.
            var motion = carrying ? momentum : p.attachedCC.velocity;
            motion.y = p.vSpeed.y;
            float had = carrying ? Mathf.Max(0f, motion.magnitude - Plugin.CloseLoss.Value)
                                 : Mathf.Max(motion.magnitude, p.attachedCC.velocity.magnitude);
            open = true;
            carrying = false;
            fall = 0f;
            dir = cam.forward;
            // Turning sharply away from where you were moving costs some speed.
            float align = motion.sqrMagnitude > 1f ? Vector3.Dot(motion.normalized, dir) : 1f;
            if (align < 0f) had *= Mathf.Lerp(1f, 0.6f, -align);
            speed = Mathf.Clamp(had, Plugin.StartSpeed.Value, Plugin.Max);
            lastPos = p.transform.position;
            p.enabled = false;
            Body.Raise(p);
            velocity = dir * speed;
            var cc = p.attachedCC;
            if (Plugin.Pose.Value && !shrunk)
            {
                savedHeight = cc.height;
                savedRadius = cc.radius;
                cc.radius = savedRadius * 0.8f; // a capsule cannot be shorter than twice its radius
                cc.height = Mathf.Max(cc.radius * 2f, savedHeight * Plugin.HitboxHeight.Value);
                shrunk = true;
            }
            nextLog = 0f;
            openedAt = Time.unscaledTime;
            ResetLean(p);
            Pose.Unfreeze();
            Pose.NewFlight(p);
            Log($"wingsuit OPEN at speed {speed:F1}");
        }

        internal static void Close(string why)
        {
            if (!open) return;
            open = false;
            Bank = 0f;
            Pose.Restore();
            if (player == null) return;
            var cc = player.attachedCC;
            if (shrunk && cc != null)
            {
                // Lift first so the taller hitbox does not end up inside the floor.
                float grow = savedHeight - cc.height;
                if (cc.enabled) cc.Move(Vector3.up * (grow * 0.5f));
                cc.height = savedHeight;
                cc.radius = savedRadius;
            }
            shrunk = false;
            ResetFall(player);
            if (why == "key")
            {
                // Closing in mid-air keeps the downward speed, so it cannot be used to cancel a fall.
                float vy = Mathf.Min(0f, velocity.y);
                var v = player.vSpeed; v.y = vy; player.vSpeed = v;
                player.vSpeedVal = vy;
                player.ownVelocityY = vy;
                momentum = new Vector3(velocity.x, 0f, velocity.z);
                momentum = Vector3.ClampMagnitude(momentum, Mathf.Max(0f, momentum.magnitude - Plugin.CloseLoss.Value));
                gameAlong = 0f;
                carryVelocity = momentum + Vector3.up * vy;
                lastFall = vy;
                lastPos = player.transform.position;
                carrying = true;
            }
            ResetLean(player);
            player.enabled = true;
            Log($"wingsuit CLOSED ({why}): " + State(player));
        }

        static void ResetLean(PlayerMovement p)
        {
            p.leanAmount = 0f;
            if (p.IK != null) p.IK.LeanTwist = 0f;
        }

        static float lowestZoom = 3f;

        // The game ignores the mouse wheel while its movement script is off, so zoom here.
        internal static void Zoom()
        {
            var view = player != null ? player.camPivot : null;
            if (view == null) return;
            if (!open) { if (player.enabled && view.ZoomLevel > 0f) lowestZoom = Mathf.Min(lowestZoom, view.ZoomLevel); return; }
            float wheel = Input.mouseScrollDelta.y;
            if (!Plugin.CameraSwitch.Value || wheel == 0f || view.zoomlock || Time.timeScale == 0f) return;
            view.ZoomLevel = Mathf.Clamp(view.ZoomLevel + Mathf.Sign(wheel) * 0.5f, lowestZoom, 5f);
            view.FirstPerson = view.ZoomLevel >= 5f;
        }

        internal static void ApplyBody()
        {
            if (player == null || Time.deltaTime <= 0f) return;
            if (open) Body.Follow(player);
            else if (player.enabled) Body.Remember(player);
        }

        static float busyAt, stillSince;

        internal static void LateHands()
        {
            if (player == null || Time.deltaTime <= 0f) return;
            var pivot = player.camPivot;
            bool first = pivot != null && pivot.FirstPerson;
            if (open)
            {
                if (first && shrunk && Plugin.FirstPose.Value) Pose.Hands(player);
                return;
            }
            // Note how she holds the weapon while standing still and doing nothing with it.
            var shoot = player.playerShoot;
            var cc = player.attachedCC;
            if (Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.anyKeyDown) busyAt = Time.time;
            bool still = first && player.enabled && shoot != null && shoot.currentlyHeld != null && !shoot.ads
                && !player.IsSprinting && player.IsOnGround && cc != null && cc.velocity.sqrMagnitude < 0.04f;
            if (!still) { stillSince = Time.time; return; }
            if (Time.time - stillSince < 1f || Time.time - busyAt < 3f) return;
            stillSince = Time.time;
            if (!shoot.reloading) Pose.Capture(player, true);
        }

        internal static void DrawScreenIcon()
        {
            if (open && player != null && Plugin.ShowScreenIcon.Value) ScreenIcon.Draw(player);
        }

        static Vector3 windPos;

        internal static void ApplyWings()
        {
            if (player == null || Time.deltaTime <= 0f) return;
            var pivot = player.camPivot;
            bool visible = Plugin.ShowWings.Value && (pivot == null || !pivot.FirstPerson);
            Wings.Update(player, open, visible);
        }

        internal static void UpdateWind()
        {
            var p = player;
            if (p == null || p.attachedCC == null || Time.deltaTime <= 0f) { Wind.Stop(); return; }
            var pos = p.transform.position;
            float moved = (pos - windPos).magnitude;
            windPos = pos;
            bool air = open || carrying || (!p.attachedCC.isGrounded && !p.IsOnGround && p.airTime > 0.1f);
            float actual = moved / Time.deltaTime;
            if (moved > 8f && actual > 200f) actual = 0f; // teleport or load
            windSpeed = Mathf.Lerp(windSpeed, air ? actual : 0f, 1f - Mathf.Exp(-6f * Time.deltaTime));
            Wind.Set(windSpeed);
        }

        internal static void DrawHud()
        {
            if (!Plugin.ShowHud.Value || player == null) return;
            var p = player;
            var cc = p.attachedCC;
            if (cc == null) return;
            var v = open ? velocity : cc.velocity;
            float total = v.magnitude;
            float angle = total > 0.1f ? Mathf.Asin(Mathf.Clamp(v.y / total, -1f, 1f)) * Mathf.Rad2Deg : 0f;
            string ground = Physics.Raycast(p.transform.position, Vector3.down, out RaycastHit hit, 2000f, p.jumpLayers.value)
                ? $"{hit.distance:F0} m" : "?";
            string landing = Severity(Mathf.Max(0f, -v.y), total, true) > Limits().safe ? "TOO FAST" : "safe";
            GUI.Box(new Rect(10f, 10f, 260f, 130f), "Wingsuit " + (open ? "OPEN" : "closed"));
            GUI.Label(new Rect(20f, 32f, 250f, 22f), $"Speed: {total:F0} m/s ({total * 3.6f:F0} km/h)");
            GUI.Label(new Rect(20f, 52f, 250f, 22f), $"Vertical: {v.y:F0} m/s - landing: {landing}");
            GUI.Label(new Rect(20f, 72f, 250f, 22f), $"Angle: {angle:F0} deg");
            GUI.Label(new Rect(20f, 92f, 250f, 22f), $"Above ground: {ground}");
            GUI.Label(new Rect(20f, 112f, 250f, 22f), $"Altitude: {p.transform.position.y:F0} m");
        }

        internal static void ApplyShake()
        {
            if ((!open && !carrying) || player == null || Time.deltaTime <= 0f) return;
            var cam = player.maincam;
            if (cam == null) return;
            var v = open ? velocity : carryVelocity;
            float total = v.magnitude;
            float amount = Mathf.Clamp01((total - 15f) / 60f) * 0.8f;
            // Harder shake when something is close ahead and hitting it would hurt.
            if (total > 1f && Physics.Raycast(player.transform.position, v / total, out RaycastHit hit, total * 1.2f, player.jumpLayers.value)
                && Severity(Mathf.Max(0f, -Vector3.Dot(v, hit.normal)), total, hit.normal.y > 0.7f) > Limits().safe)
                amount += 0.6f;
            Shake.Apply(cam.transform, amount * Plugin.Shake.Value);
        }

        internal static void ApplyPose()
        {
            if (!open || !shrunk || player == null) return;
            var pivot = player.camPivot;
            bool first = pivot != null && pivot.FirstPerson;
            if (first && !Plugin.FirstPose.Value) return;
            Pose.Apply(player, first ? Heading() : dir, first);
        }

        static float camYaw, swing, quickUntil;

        static Vector3 Heading()
        {
            var cam = player.cameraTransform;
            if (cam == null || Time.deltaTime <= 0f) return dir;
            float yaw = cam.eulerAngles.y;
            if (Mathf.Abs(Mathf.DeltaAngle(camYaw, yaw)) / Time.deltaTime > 180f) quickUntil = Time.time + 0.6f;
            camYaw = yaw;
            bool armed = player.playerShoot != null && player.playerShoot.currentlyHeld != null;
            bool quick = armed || Time.time < quickUntil;
            float to = quick ? Mathf.DeltaAngle(Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, yaw) : 0f;
            swing = Mathf.MoveTowardsAngle(swing, to, (quick ? 720f : 120f) * Time.deltaTime);
            return Quaternion.AngleAxis(swing, Vector3.up) * dir;
        }

        // Stop the game counting the glide as one long fall.
        static void ResetFall(PlayerMovement p)
        {
            var v = p.vSpeed; v.y = 0f; p.vSpeed = v;
            p.vSpeedVal = 0f;
            p.ownVelocityY = 0f;
            p.airTime = 0f;
            p.possibleDamage = 0f;
            p.verticalDistanceTraveled = 0f;
            p.startfallYPosition = p.transform.position.y;
        }
    }

    // Runs beside the game instead of patching it. While gliding, the game's own
    // PlayerMovement is switched off, then switched back on when the wingsuit closes.
    public class WingsuitBehaviour : MonoBehaviour
    {
        public WingsuitBehaviour(IntPtr ptr) : base(ptr) { }

        bool failed;

        bool hudFailed, poseLogged;
        float poseRetry;

        void Update()
        {
            Shake.Restore();
            Pose.Restore(); // undo last frame's pose before the animator runs
            try { Flight.Frame(); Flight.Zoom(); }
            catch (Exception e)
            {
                if (!failed) { failed = true; Plugin.Logger.LogError(e); }
                Flight.Close("error");
            }
        }

        bool shakeFailed, windFailed, wingsFailed, bodyFailed, iconFailed;

        void LateUpdate()
        {
            if (!windFailed)
            {
                try { Flight.UpdateWind(); }
                catch (Exception e) { windFailed = true; Wind.Stop(); Plugin.Logger.LogError("Wind off: " + e); }
            }
            if (!shakeFailed)
            {
                try { Flight.ApplyShake(); }
                catch (Exception e) { shakeFailed = true; Shake.Restore(); Plugin.Logger.LogError("Shake off: " + e); }
            }
            if (!bodyFailed)
            {
                try { Flight.ApplyBody(); }
                catch (Exception e) { bodyFailed = true; Plugin.Logger.LogError("Body follow off: " + e); }
            }
            if (Time.unscaledTime >= poseRetry)
            {
                try { Flight.ApplyPose(); }
                catch (Exception e)
                {
                    poseRetry = Time.unscaledTime + 1f;
                    Pose.Restore();
                    Pose.Forget();
                    if (!poseLogged) { poseLogged = true; Plugin.Logger.LogError("Pose error, retrying: " + e); }
                }
            }
            ImplantIcon.Update();
            if (!hooked) { hooked = true; Hook(); }
            // After the pose, so the wings follow the posed body.
            if (wingsFailed) return;
            try { Flight.ApplyWings(); }
            catch (Exception e) { wingsFailed = true; Wings.Hide(); Plugin.Logger.LogError("Wings off: " + e); }
        }

        bool hooked, lateFailed;
        static Il2CppSystem.Object keptAlive;

        // Unity raises this after every LateUpdate, so the game has finished moving the menu, camera and weapon.
        void Hook()
        {
            try
            {
                var canvas = Type.GetType("UnityEngine.Canvas, UnityEngine.UIModule", true);
                var add = canvas.GetMethod("add_willRenderCanvases");
                var type = add.GetParameters()[0].ParameterType;
                var convert = type.GetMethod("op_Implicit", new[] { typeof(Action) });
                var callback = convert.Invoke(null, new object[] { new Action(BeforeDraw) });
                keptAlive = (Il2CppSystem.Object)callback;
                add.Invoke(null, new[] { callback });
                Logger.LogInfo("late update hooked");
            }
            catch (Exception e) { Plugin.Logger.LogWarning("Late update not available: " + e); }
        }

        static int lateFrame;

        void BeforeDraw()
        {
            if (lateFailed || lateFrame == Time.frameCount) return;
            lateFrame = Time.frameCount;
            try
            {
                ImplantIcon.Reposition();
                Flight.LateHands();
            }
            catch (Exception e) { lateFailed = true; Plugin.Logger.LogError("Late update off: " + e); }
        }

        static ManualLogSource Logger => Plugin.Logger;

        void OnGUI()
        {
            ImplantIcon.Draw();
            if (!iconFailed)
            {
                try { Flight.DrawScreenIcon(); }
                catch (Exception e) { iconFailed = true; Plugin.Logger.LogError("Screen icon off: " + e); }
            }
            if (hudFailed) return;
            try { Flight.DrawHud(); }
            catch (Exception e) { hudFailed = true; Plugin.Logger.LogError("HUD off: " + e); }
        }
    }
}
