using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace PeripeteiaWingsuit
{
    // Wind made from filtered noise, so the mod needs no sound files.
    internal static class Wind
    {
        static AudioSource source;
        static bool failed;

        internal static void Set(float speed)
        {
            if (failed) return;
            try
            {
                // Silent below the start speed, mostly there by double that, full at very high speed.
                float start = Plugin.WindStart.Value / 3.6f;
                float early = Mathf.Clamp01((speed - start) / start);
                float high = Mathf.Clamp01((speed - start * 2f) / Mathf.Max(1f, Plugin.WindFull.Value / 3.6f - start * 2f));
                float target = Plugin.WindVolume.Value * (0.45f * Mathf.SmoothStep(0f, 1f, early) + 0.55f * high);
                if (source == null)
                {
                    if (target <= 0f) return;
                    Create();
                }
                // Fade, so the wind never starts or cuts off abruptly.
                float volume = Mathf.MoveTowards(source.volume, target, Time.unscaledDeltaTime * (target > source.volume ? 0.6f : 0.5f));
                source.volume = volume;
                if (early > 0f) source.pitch = 0.75f + early * 0.3f + high * 0.8f;
                if (volume > 0f && !source.isPlaying) source.Play();
                else if (volume <= 0f && source.isPlaying) source.Stop();
            }
            catch (Exception e) { failed = true; Plugin.Logger.LogError("Wind off: " + e); }
        }

        internal static void Prepare() { if (source == null) Create(); }

        // Immediate silence for pause, loading and errors.
        internal static void Stop()
        {
            if (source == null) return;
            source.volume = 0f;
            source.Stop();
        }

        static void Create()
        {
            const int rate = 44100, length = rate * 4, fade = rate / 2;
            var random = new System.Random(1);
            var raw = new float[length + fade];
            float low = 0f, lower = 0f;
            for (int i = 0; i < raw.Length; i++)
            {
                float white = (float)(random.NextDouble() * 2.0 - 1.0);
                low += 0.12f * (white - low);
                lower += 0.02f * (white - lower);
                float gust = 0.85f + 0.15f * Mathf.Sin(i * 2f * Mathf.PI * 3f / length);
                raw[i] = Mathf.Clamp((low * 1.2f + lower * 2f) * gust, -1f, 1f);
            }
            var data = new Il2CppStructArray<float>(length);
            for (int i = 0; i < length; i++)
            {
                // Blend the tail into the start so the loop has no click.
                float t = i < fade ? (float)i / fade : 1f;
                float sample = i < fade ? raw[i] * t + raw[length + i] * (1f - t) : raw[i];
                data[i] = sample;
            }
            var clip = AudioClip.Create("wingsuit wind", length, 1, rate, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;

            var holder = new GameObject("WingsuitWind");
            UnityEngine.Object.DontDestroyOnLoad(holder);
            source = holder.AddComponent<AudioSource>();
            source.clip = clip;
            source.loop = true;
            source.spatialBlend = 0f;
            source.playOnAwake = false;
            source.volume = 0f;
        }
    }

    // Turns the character's bones after the animator, and puts them back before the next frame.
    internal static class Pose
    {
        static readonly List<(Transform bone, Vector3 position, Quaternion rotation)> saved =
            new List<(Transform, Vector3, Quaternion)>();

        static readonly Dictionary<int, (Vector3 position, Quaternion rotation)> frozen =
            new Dictionary<int, (Vector3, Quaternion)>();

        internal static void Forget() { saved.Clear(); frozen.Clear(); grips.Clear(); sleeves.Clear(); }

        // Take a fresh still frame the next time the pose is applied.
        internal static void Unfreeze() => frozen.Clear();

        // Holds a bone at its first flying frame, so the animation underneath cannot bounce it.
        static void Freeze(Transform bone)
        {
            if (bone == null) return;
            Save(bone);
            if (Time.time < settleUntil) return; // let the animator reach the new view's pose first
            int id = bone.GetInstanceID();
            if (frozen.TryGetValue(id, out var still))
            {
                bone.localPosition = still.position;
                bone.localRotation = still.rotation;
            }
            else frozen[id] = (bone.localPosition, bone.localRotation);
        }

        static bool? lastFirst;
        static float settleUntil;

        // Nothing noted in the other camera view may carry over to this one.
        static void SwitchView(PlayerMovement player, bool firstPerson)
        {
            if (lastFirst == firstPerson) return;
            bool switched = lastFirst != null;
            lastFirst = firstPerson;
            if (!switched) return;
            frozen.Clear();
            DropGuesses();
            settleUntil = Time.time + 0.35f;
            drawnAt = Time.time;
            if (!firstPerson) Body.Level(player);
        }

        static readonly List<Renderer> hidden = new List<Renderer>();

        static void Hide(Transform held)
        {
            foreach (var renderer in held.GetComponentsInChildren<Renderer>(false))
            {
                if (renderer == null || !renderer.enabled) continue;
                renderer.enabled = false;
                hidden.Add(renderer);
            }
        }

        internal static void Restore()
        {
            foreach (var renderer in hidden) if (renderer != null) renderer.enabled = true;
            hidden.Clear();
            for (int i = saved.Count - 1; i >= 0; i--)
            {
                var (bone, position, rotation) = saved[i];
                if (bone == null) continue;
                bone.localPosition = position;
                bone.localRotation = rotation;
            }
            saved.Clear();
        }

        static void Save(Transform bone) => saved.Add((bone, bone.localPosition, bone.localRotation));

        // How the arms sit on each weapon: shoulders relative to it, everything below relative to its parent.
        class Grip
        {
            public bool standing;
            public readonly List<(Transform, Vector3, Quaternion)> shoulders = new List<(Transform, Vector3, Quaternion)>();
            public readonly List<(Transform, Vector3, Quaternion)> limbs = new List<(Transform, Vector3, Quaternion)>();
        }

        static readonly Dictionary<int, Grip> grips = new Dictionary<int, Grip>();
        static int drawing;
        static float drawnAt;

        // Coat parts on the arms that no animation moves; they need placing even while the arms animate.
        static readonly List<(Transform, Vector3, Quaternion)> sleeves = new List<(Transform, Vector3, Quaternion)>();

        static Transform checkedItem;
        static bool isMelee;
        static float attackUntil;
        static bool attacking;
        static Transform restItem, restSlot;
        static Vector3 itemAt, slotAt;
        static Quaternion itemTurn, slotTurn;

        // A melee swing must play freely. The game's movement script, off in flight, normally
        // brings the weapon back afterwards, so put it back here.
        static Transform reloadItem;
        static Shoot reloadGun;
        static float reloadUntil;

        // Reload animations move the arms, so the grip lets go until just after one ends.
        static bool Reloading(PlayerMovement player)
        {
            var shoot = player.playerShoot;
            var item = shoot.currentlyHeld;
            if (item != reloadItem) { reloadItem = item; reloadGun = item != null ? item.GetComponent<Shoot>() : null; reloadUntil = 0f; }
            if (shoot.reloading || (reloadGun != null && reloadGun.reloading)) reloadUntil = Time.time + 0.3f;
            return Time.time < reloadUntil;
        }

        static bool Attacking(PlayerMovement player)
        {
            var item = player.playerShoot.currentlyHeld;
            if (item != checkedItem) { checkedItem = item; isMelee = item != null && item.GetComponent<meleeWeapon>() != null; }
            if (!isMelee) { attacking = false; restItem = null; return false; }
            var slot = player.WeaponSlotPivot;
            if (item != restItem) { attacking = false; attackUntil = 0f; }
            if (Input.GetMouseButton(0) || Input.GetMouseButton(1)) attackUntil = Time.time + 1.2f;
            bool now = restItem == item && Time.time < attackUntil;
            if (attacking && !now)
            {
                item.localPosition = itemAt;
                item.localRotation = itemTurn;
                if (slot != null && slot == restSlot) { slot.localPosition = slotAt; slot.localRotation = slotTurn; }
            }
            attacking = now;
            if (!now && Time.time >= attackUntil)
            {
                restItem = item;
                itemAt = item.localPosition;
                itemTurn = item.localRotation;
                restSlot = slot;
                if (slot != null) { slotAt = slot.localPosition; slotTurn = slot.localRotation; }
            }
            return now;
        }

        static void Sleeves()
        {
            foreach (var (bone, position, rotation) in sleeves)
            {
                if (bone == null) continue;
                Save(bone);
                bone.localPosition = position;
                bone.localRotation = rotation;
            }
        }

        // Grips guessed in an earlier flight are dropped; standing ones are kept.
        internal static void NewFlight(PlayerMovement player)
        {
            drawing = 0;
            lastFirst = null;
            settleUntil = 0f;
            DropGuesses();
            var gun = player.playerShoot != null ? player.playerShoot.currentlyHeld : null;
            if (gun != null) { drawing = gun.GetInstanceID(); drawnAt = Time.time - DrawTime; }
        }

        static void DropGuesses()
        {
            var guessed = new List<int>();
            foreach (var pair in grips) if (!pair.Value.standing) guessed.Add(pair.Key);
            foreach (var id in guessed) grips.Remove(id);
        }

        const float DrawTime = 1f;

        // A weapon never seen standing: let the draw animation finish before noting it.
        static void Learn(PlayerMovement player)
        {
            var gun = player.playerShoot.currentlyHeld;
            int id = gun.GetInstanceID();
            if (id != drawing) { drawing = id; drawnAt = Time.time; }
            if (!grips.ContainsKey(id) && !Attacking(player) && !Reloading(player) && Time.time - drawnAt >= DrawTime) Capture(player, false);
        }

        internal static void Capture(PlayerMovement player, bool standing)
        {
            var gun = player.playerShoot != null ? player.playerShoot.currentlyHeld : null;
            if (gun == null || player.attachedAnimator == null) return;
            var grip = new Grip { standing = standing };
            var back = Quaternion.Inverse(gun.rotation);
            var human = new HashSet<int>();
            var loose = new List<(Transform, Vector3, Quaternion)>();
            foreach (var animator in player.attachedAnimator)
            {
                if (animator == null || !animator.isActiveAndEnabled || !animator.isHuman) continue;
                for (var id = HumanBodyBones.Hips; id < HumanBodyBones.LastBone; id++)
                {
                    var bone = animator.GetBoneTransform(id);
                    if (bone != null) human.Add(bone.GetInstanceID());
                }
                foreach (var arm in new[] { Arm(animator, HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm), Arm(animator, HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm) })
                {
                    if (arm == null || gun.IsChildOf(arm)) continue;
                    grip.shoulders.Add((arm, back * (arm.position - gun.position), back * arm.rotation));
                    foreach (var part in arm.GetComponentsInChildren<Transform>(true))
                        if (part != arm && !part.IsChildOf(gun)) grip.limbs.Add((part, part.localPosition, part.localRotation));
                }
            }
            if (grip.shoulders.Count == 0) return;
            foreach (var limb in grip.limbs) if (!human.Contains(limb.Item1.GetInstanceID())) loose.Add(limb);
            sleeves.Clear();
            sleeves.AddRange(loose);
            grips[gun.GetInstanceID()] = grip;
            if (Plugin.DebugLog.Value) Plugin.Logger.LogInfo($"hands noted on {gun.name}: standing={standing} shoulders={grip.shoulders.Count} bones={grip.limbs.Count}");
        }

        internal static void Hands(PlayerMovement player)
        {
            var gun = player.playerShoot != null ? player.playerShoot.currentlyHeld : null;
            if (gun == null) return;
            if (Attacking(player) || Reloading(player) || !grips.TryGetValue(gun.GetInstanceID(), out var grip)) { Sleeves(); return; }
            foreach (var (bone, position, rotation) in grip.shoulders)
            {
                if (bone == null) continue;
                Save(bone);
                bone.position = gun.position + gun.rotation * position;
                bone.rotation = gun.rotation * rotation;
            }
            foreach (var (bone, position, rotation) in grip.limbs)
            {
                if (bone == null) continue;
                Save(bone);
                bone.localPosition = position;
                bone.localRotation = rotation;
            }
        }

        internal static void Apply(PlayerMovement player, Vector3 direction, bool firstPerson)
        {
            Restore();
            var animators = player.attachedAnimator;
            if (animators == null) return;
            SwitchView(player, firstPerson);
            var flat = new Vector3(direction.x, 0f, direction.z);
            if (flat.sqrMagnitude < 0.001f) flat = new Vector3(player.transform.forward.x, 0f, player.transform.forward.z);
            flat.Normalize();
            var right = Vector3.Cross(Vector3.up, flat);
            float pitch = Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;

            bool gunMoved = false;
            foreach (var animator in animators)
            {
                if (animator == null || !animator.isActiveAndEnabled || !animator.isHuman) continue;
                var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                if (hips == null) continue;

                // Note where the gun sits in her hand before the arms move.
                var gun = !firstPerson && !gunMoved && player.playerShoot != null ? player.playerShoot.currentlyHeld : null;
                var hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
                Vector3 grip = Vector3.zero;
                Quaternion turnInHand = Quaternion.identity;
                if (gun != null && hand != null)
                {
                    grip = Quaternion.Inverse(hand.rotation) * (gun.position - hand.position);
                    turnInHand = Quaternion.Inverse(hand.rotation) * gun.rotation;
                }

                var root = animator.transform;
                var gunWas = gun != null ? gun.rotation : Quaternion.identity;
                // First person keeps head, arms and weapon where the game has them.
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                var leftArm = Arm(animator, HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm);
                var rightArm = Arm(animator, HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm);
                var view = player.cameraTransform;
                var looking = view != null ? new Vector3(view.forward.x, 0f, view.forward.z) : flat;
                bool armed = player.playerShoot != null && player.playerShoot.currentlyHeld != null;
                bool keep = firstPerson && leftArm != null && rightArm != null && (armed || Vector3.Angle(looking, flat) < 100f);
                Vector3 headAt = Vector3.zero, leftAt = Vector3.zero, rightAt = Vector3.zero;
                Quaternion headTurn = Quaternion.identity, leftTurn = Quaternion.identity, rightTurn = Quaternion.identity;
                if (keep && armed)
                {
                    Learn(player);
                    Hands(player);
                }
                if (keep)
                {
                    if (head != null) { headAt = head.position; headTurn = head.rotation; }
                    leftAt = leftArm.position; leftTurn = leftArm.rotation;
                    rightAt = rightArm.position; rightTurn = rightArm.rotation;
                }
                for (var bone = hips; bone != null && bone != root; bone = bone.parent) Freeze(bone);
                for (var id = HumanBodyBones.Hips + 1; id < HumanBodyBones.LastBone; id++)
                {
                    int i = (int)id;
                    if (keep && ((i >= 11 && i <= 18) || (i >= 24 && i <= 53))) continue;
                    Freeze(animator.GetBoneTransform(id));
                }

                var facing = animator.transform.forward;
                facing.y = 0f;
                // 90 degrees = lying flat; more when diving, less when climbing.
                var turn = Quaternion.AngleAxis(-Flight.Bank, direction.normalized) * Quaternion.AngleAxis(90f - pitch, right) * Quaternion.FromToRotation(facing.normalized, flat);
                Save(hips);
                hips.rotation = turn * hips.rotation;

                // Skydiver pose: arms swept back, legs straight with soft knees, head looking ahead.
                // Arched skydiver pose: hips lowest, head and feet raised to about the same height.
                var feet = turn * Vector3.down;
                var chest = turn * Vector3.up;
                var side = turn * (Quaternion.FromToRotation(Vector3.forward, facing.normalized) * Vector3.right);
                var back = turn * -facing.normalized;
                // Parents first, so each child is aimed after the bone above it has moved.
                Point(animator, HumanBodyBones.Hips, HumanBodyBones.Spine, chest + back * 0.15f);
                Point(animator, HumanBodyBones.Spine, HumanBodyBones.Chest, chest + back * 0.35f);
                Point(animator, HumanBodyBones.Chest, HumanBodyBones.Neck, chest + back * 0.5f);
                if (!keep) Point(animator, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, feet - side * 0.24f - back * 0.31f);
                if (!keep) Point(animator, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, feet - side * 0.08f - back * 0.23f);
                if (!keep) Point(animator, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, feet + side * 0.24f - back * 0.31f);
                if (!keep) Point(animator, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, feet + side * 0.08f - back * 0.23f);
                Point(animator, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, feet - side * 0.14f + back * 0.08f);
                Point(animator, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, feet - side * 0.14f + back * 0.18f);
                Point(animator, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, feet + side * 0.14f + back * 0.08f);
                Point(animator, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, feet + side * 0.14f + back * 0.18f);
                if (head != null)
                {
                    Save(head);
                    head.rotation = Quaternion.AngleAxis(-45f, right) * head.rotation;
                }
                if (keep)
                {
                    // Slide the lying body until its shoulders meet the arms, so nothing stretches in view.
                    var mid = (leftArm.position + rightArm.position) * 0.5f;
                    if (view == null || !view.IsChildOf(hips)) hips.position += (leftAt + rightAt) * 0.5f - mid;
                    Put(leftArm, leftAt, leftTurn);
                    Put(rightArm, rightAt, rightTurn);
                    if (head != null) Put(head, headAt, headTurn);
                }
                else if (firstPerson && head != null && view != null && !view.IsChildOf(hips))
                    hips.position += view.position - chest * 0.22f + feet * 0.12f - head.position;
                if (gun != null && hand != null)
                {
                    gunMoved = true;
                    if (!Plugin.ShowGun.Value) Hide(gun);
                    else
                    {
                        // Aim along the flight, hands in front of her eyes, the same for every weapon.
                        var aim = direction.normalized;
                        var up = Vector3.Cross(aim, right).normalized;
                        var turned = Quaternion.LookRotation(aim, up) * Quaternion.Inverse(Quaternion.LookRotation(facing.normalized, Vector3.up)) * gunWas;
                        if (head != null)
                        {
                            var eyes = head.position;
                            Reach(animator, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, eyes + aim * 0.26f + right * 0.05f - up * 0.05f, right - up);
                            Reach(animator, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, eyes + aim * 0.42f - right * 0.01f - up * 0.08f, -right - up);
                            Save(hand);
                            hand.rotation = turned * Quaternion.Inverse(turnInHand);
                        }
                        Save(gun);
                        gun.rotation = hand.rotation * turnInHand;
                        gun.position = hand.position + hand.rotation * grip;
                    }
                }
            }
        }

        static Transform Arm(Animator animator, HumanBodyBones shoulder, HumanBodyBones upper)
        {
            var bone = animator.GetBoneTransform(shoulder);
            return bone != null ? bone : animator.GetBoneTransform(upper);
        }

        static void Put(Transform bone, Vector3 position, Quaternion rotation)
        {
            Save(bone);
            bone.position = position;
            bone.rotation = rotation;
        }

        // Bends an arm so the hand lands on the target, elbow towards the pole.
        static void Reach(Animator animator, HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones hand, Vector3 target, Vector3 pole)
        {
            var a = animator.GetBoneTransform(upper);
            var b = animator.GetBoneTransform(lower);
            var c = animator.GetBoneTransform(hand);
            if (a == null || b == null || c == null) return;
            float first = Vector3.Distance(a.position, b.position), second = Vector3.Distance(b.position, c.position);
            var to = target - a.position;
            float far = Mathf.Clamp(to.magnitude, Mathf.Abs(first - second) + 0.001f, first + second - 0.001f);
            var line = to.normalized;
            float cos = Mathf.Clamp((first * first + far * far - second * second) / (2f * first * far), -1f, 1f);
            var out_ = Vector3.ProjectOnPlane(pole, line).normalized;
            var elbow = a.position + (line * cos + out_ * Mathf.Sqrt(1f - cos * cos)) * first;
            Point(animator, upper, lower, elbow - a.position);
            Point(animator, lower, hand, target - b.position);
        }

        static void Point(Animator animator, HumanBodyBones from, HumanBodyBones to, Vector3 direction)
        {
            var bone = animator.GetBoneTransform(from);
            var child = animator.GetBoneTransform(to);
            if (bone == null || child == null) return;
            Save(bone);
            bone.rotation = Quaternion.FromToRotation(child.position - bone.position, direction.normalized) * bone.rotation;
        }
    }

    // Small camera wobble, undone at the start of the next frame.
    internal static class Shake
    {
        static Transform camera;
        static Quaternion original;

        internal static void Forget() => camera = null;

        internal static void Restore()
        {
            if (camera != null) camera.localRotation = original;
            camera = null;
        }

        internal static void Apply(Transform target, float degrees)
        {
            Restore();
            if (degrees <= 0f) return;
            camera = target;
            original = target.localRotation;
            float t = Time.time * 22f;
            float x = (Mathf.PerlinNoise(t, 0.3f) - 0.5f) * 2f * degrees;
            float y = (Mathf.PerlinNoise(0.7f, t) - 0.5f) * 2f * degrees;
            target.localRotation = original * Quaternion.Euler(x, y, 0f);
        }
    }
}
