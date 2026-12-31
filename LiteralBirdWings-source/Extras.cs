using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace PeripeteiaWingsuit
{
    internal static class Art
    {
        // Wing geometry: vertex count, index count, (x y z u v) per vertex, then 16-bit indices.
        internal static Mesh LoadMesh(string name)
        {
            using var stream = typeof(Art).Assembly.GetManifestResourceStream(name);
            using var zip = new GZipStream(stream, CompressionMode.Decompress);
            using var read = new BinaryReader(zip);
            int count = read.ReadInt32(), indices = read.ReadInt32();
            var vertices = new Il2CppStructArray<Vector3>(count);
            var uv = new Il2CppStructArray<Vector2>(count);
            for (int i = 0; i < count; i++)
            {
                vertices[i] = new Vector3(read.ReadSingle(), read.ReadSingle(), read.ReadSingle());
                uv[i] = new Vector2(read.ReadSingle(), read.ReadSingle());
            }
            var triangles = new Il2CppStructArray<int>(indices);
            for (int i = 0; i < indices; i++) triangles[i] = read.ReadUInt16();
            var mesh = new Mesh();
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return mesh;
        }

        // Textures are stored as gzipped raw RGBA pixels inside the DLL.
        // Raw RGBA bytes, bottom row first.
        internal static byte[] Bytes(string name, int width, int height)
        {
            var bytes = new byte[width * height * 4];
            using (var stream = typeof(Art).Assembly.GetManifestResourceStream(name))
            using (var zip = new GZipStream(stream, CompressionMode.Decompress))
            {
                int read = 0, n;
                while (read < bytes.Length && (n = zip.Read(bytes, read, bytes.Length - read)) > 0) read += n;
            }
            return bytes;
        }

        internal static Texture2D Load(string name, int width, int height)
        {
            var bytes = Bytes(name, width, height);
            var pixels = new Il2CppStructArray<Color32>(width * height);
            for (int i = 0; i < width * height; i++)
                pixels[i] = new Color32(bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]);
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.Apply();
            texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return texture;
        }
    }

    // Implant wings built from real geometry, lit by the same shader as Marie herself.
    // They stay folded on her back (under the coat) and spread while flying.
    internal static class Wings
    {
        static GameObject left, right;
        static Material material;
        static Mesh mesh;
        static float amount;
        static string state;

        internal static void Hide()
        {
            if (left != null) left.SetActive(false);
            if (right != null) right.SetActive(false);
        }

        internal static void Update(PlayerMovement player, bool open, bool visible)
        {
            amount = Mathf.MoveTowards(amount, open ? 1f : 0f, Time.deltaTime / Mathf.Max(0.05f, Plugin.WingTime.Value));
            if (Prepare(player)) return;
            string now = $"wings: open={open} thirdPerson={visible} shown={left != null && left.activeSelf}";
            if (now != state) { state = now; if (Plugin.DebugLog.Value) Plugin.Logger.LogInfo(now); }
            if (!visible) { Hide(); return; }
            var animators = player.attachedAnimator;
            if (animators == null) return;
            foreach (var animator in animators)
            {
                if (animator == null || !animator.isActiveAndEnabled || !animator.isHuman) continue;
                var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                var chest = animator.GetBoneTransform(HumanBodyBones.Chest) ?? animator.GetBoneTransform(HumanBodyBones.Spine);
                var neck = animator.GetBoneTransform(HumanBodyBones.Neck) ?? animator.GetBoneTransform(HumanBodyBones.Head);
                var leftArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                var rightArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                var elbow = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                var hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
                if (hips == null || chest == null || neck == null || leftArm == null || rightArm == null || elbow == null || hand == null) continue;
                if (amount <= 0f && !ShowFolded(animator)) { Hide(); return; }
                if (left == null || right == null) Create(animator);

                var up = (neck.position - hips.position).normalized;
                var side = Vector3.ProjectOnPlane(rightArm.position - leftArm.position, up).normalized;
                var back = Vector3.Cross(up, side);
                // How far her hand reaches from the spine with the arm stretched out.
                float reach = Vector3.Distance(leftArm.position, rightArm.position) * 0.5f
                    + Vector3.Distance(rightArm.position, elbow.position) + Vector3.Distance(elbow.position, hand.position);

                float t = Mathf.SmoothStep(0f, 1f, amount);
                // Positions are in centimetres from her chest bone: X apart, Y up, Z out of her back.
                var offset = Vector3.Lerp(
                    new Vector3(0f, 0f, 4f),
                    new Vector3(0f, 0f, 7f), t) * 0.01f;
                var root = chest.position + up * offset.y + back * offset.z;
                float angle = Mathf.Lerp(-80f, 10f, t);
                float lift = Mathf.Lerp(0f, Plugin.WingSweep.Value, t);
                float tilt = 0f * t;
                float length = reach * Mathf.Lerp(0.4f, Plugin.WingScale.Value, t);
                float roll = Flight.Bank * 0.35f * t;
                Place(left, root - side * offset.x, -side, up, back, angle + roll, lift, tilt, length);
                Place(right, root + side * offset.x, side, up, back, angle - roll, lift, tilt, length);
                return;
            }
        }

        static int warmFrames;

        // Draws the new wings, too small to see, for a few frames so the game readies their shader early.
        static bool Prepare(PlayerMovement player)
        {
            if (warmFrames > 0)
            {
                warmFrames--;
                if (warmFrames == 0) Hide();
                else return true;
            }
            if (left != null && right != null) return false;
            var cam = player.cameraTransform;
            var animators = player.attachedAnimator;
            if (cam == null || animators == null) return false;
            foreach (var animator in animators)
            {
                if (animator == null || !animator.isActiveAndEnabled || !animator.isHuman) continue;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Create(animator);
                Wind.Prepare();
                Plugin.Logger.LogInfo($"wing and wind setup took {watch.ElapsedMilliseconds} ms");
                foreach (var wing in new[] { left, right })
                {
                    wing.transform.position = cam.position + cam.forward;
                    wing.transform.localScale = Vector3.one * 0.001f;
                    wing.SetActive(true);
                }
                warmFrames = 5;
                return true;
            }
            return false;
        }

        // Auto: folded wings are hidden while she wears something that would have them poking through.
        static bool ShowFolded(Animator animator)
        {
            if (Time.unscaledTime >= nextCoatCheck)
            {
                nextCoatCheck = Time.unscaledTime + 0.5f;
                coat = false;
                foreach (var renderer in animator.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                {
                    if (renderer == null || !renderer.enabled) continue;
                    var name = renderer.name.ToLowerInvariant();
                    if (name.Contains("coat") || name.Contains("jacket") || name.Contains("poncho")) { coat = true; break; }
                }
            }
            return !coat;
        }

        static float nextCoatCheck;
        static bool coat;

        static void Place(GameObject wing, Vector3 root, Vector3 side, Vector3 up, Vector3 back, float raise, float sweep, float tilt, float length)
        {
            float angle = raise * Mathf.Deg2Rad, lift = sweep * Mathf.Deg2Rad;
            var x = (side * Mathf.Cos(angle) + up * Mathf.Sin(angle)) * Mathf.Cos(lift) + back * Mathf.Sin(lift);
            var y = Vector3.ProjectOnPlane(up * Mathf.Cos(angle) - side * Mathf.Sin(angle), x).normalized;
            // Tilt turns the wing about its own length: positive leans its top edge away from her.
            var z = Vector3.Cross(x, y);
            if (Vector3.Dot(z, back) < 0f) z = -z;
            y = (y * Mathf.Cos(tilt * Mathf.Deg2Rad) + z * Mathf.Sin(tilt * Mathf.Deg2Rad)).normalized;
            wing.transform.position = root;
            wing.transform.rotation = Quaternion.LookRotation(Vector3.Cross(x, y), y);
            wing.transform.localScale = Vector3.one * length;
            wing.SetActive(true);
        }

        // Copying one of her own materials gives the wings the game's lighting and fog.
        static void Create(Animator animator)
        {
            if (material == null)
            {
                Material source = null;
                foreach (var renderer in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var m = renderer != null ? renderer.sharedMaterial : null;
                    if (m == null || m.shader == null) continue;
                    Plugin.Logger.LogInfo($"body renderer '{renderer.name}' material '{m.name}' shader '{m.shader.name}'");
                    if (source == null && m.renderQueue < 2500) source = m;
                }
                var palette = Art.Load("palette", 20, 4);
                palette.filterMode = FilterMode.Point;
                if (source != null) material = new Material(source);
                else material = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Sprites/Default"));
                material.hideFlags = HideFlags.DontUnloadUnusedAsset;
                Strip();
                material.mainTexture = palette;
                Set("_MainTex", palette);
                Set("_BaseMap", palette);
                Set("_BaseColorMap", palette);
                Colour("_Color", Color.white);
                Colour("_BaseColor", Color.white);
                Colour("_EmissionColor", Color.black);
                Value("_Smoothness", 0.55f);
                Value("_Glossiness", 0.55f);
                Value("_Metallic", 0.35f);
                Plugin.Logger.LogInfo($"wing material uses shader '{material.shader.name}'");
            }
            if (mesh == null) mesh = Art.LoadMesh("mesh");
            left = One(animator.gameObject.layer);
            right = One(animator.gameObject.layer);
        }

        // Remove the copied material's own textures (skin normals, glow and so on).
        static void Strip()
        {
            try
            {
                foreach (var name in material.GetTexturePropertyNames())
                {
                    if (name.Contains("Bump") || name.Contains("Normal") || name.Contains("Emissi") || name.Contains("Mask") || name.Contains("Detail"))
                        material.SetTexture(name, null);
                }
                material.DisableKeyword("_NORMALMAP");
                material.DisableKeyword("_EMISSION");
            }
            catch (Exception e) { Plugin.Logger.LogWarning("Could not strip the wing material: " + e.Message); }
        }

        static void Set(string name, Texture texture) { if (material.HasProperty(name)) material.SetTexture(name, texture); }
        static void Colour(string name, Color color) { if (material.HasProperty(name)) material.SetColor(name, color); }
        static void Value(string name, float value) { if (material.HasProperty(name)) material.SetFloat(name, value); }

        static GameObject One(int layer)
        {
            var wing = new GameObject("LiteralBirdWing");
            wing.layer = layer;
            wing.AddComponent<MeshFilter>().sharedMesh = mesh;
            wing.AddComponent<MeshRenderer>().sharedMaterial = material;
            return wing;
        }
    }

    // Shows the wings' picture next to the default implants on the Marie tab.
    internal static class ImplantIcon
    {
        static AugSelect menu;
        static Texture2D picture;
        static bool inMenu, onTab;
        static float fade = 1f;
        static object nodeImage;
        static string tabs;
        static GUIStyle style;
        static float nextSearch;
        static bool failed, hovering, shown;
        static Rect area;

        // The game's own item description, so the font, shading and cursor following match.
        static void Hover()
        {
            var objects = GameObjects.Instance;
            var inventory = objects != null ? objects.inventory3D : null;
            if (inventory == null) return;
            bool over = false;
            if (shown && onTab)
            {
                var mouse = Input.mousePosition;
                over = Vector2.Distance(new Vector2(mouse.x, Screen.height - mouse.y), area.center) <= area.width * 0.45f;
            }
            if (over)
                inventory.setDescriptionText("Bird Wings", $"Press {Plugin.Key.Value} in mid-air to spread or fold your wings.");
            else if (hovering && StillOurs(inventory)) inventory.clearDescriptionText();
            hovering = over;
        }

        static bool StillOurs(Inventory3D inventory)
        {
            foreach (var name in new[] { "ItemDescription", "ItemExtraDesc" })
            {
                var property = typeof(Inventory3D).GetProperty(name);
                var label = property?.GetValue(inventory);
                if (label == null) continue;
                var text = property.PropertyType.GetProperty("text")?.GetValue(label) as string;
                if (text != null && text.Contains("Bird Wings")) return true;
            }
            return false;
        }

        internal static void Update()
        {
            if (failed) return;
            try
            {
                shown = Plugin.ShowIcon.Value && Place();
                onTab = shown && OnMarieTab();
                fade = shown ? menu.defaultAugIcons[menu.defaultAugIcons.Length - 1].color.a : 1f;
                if (!onTab) fade *= fade;
                Hover();
                if (shown) inMenu = PlaceInMenu();
                else { inMenu = false; HideNode(); }
            }
            catch (Exception e) { failed = true; shown = false; Plugin.Logger.LogError("Implant icon off: " + e); }
        }

        internal static void Reposition()
        {
            if (failed || !shown || !inMenu) return;
            if (Place()) inMenu = PlaceInMenu();
        }

        static GameObject node;
        static bool nodeFailed;

        // Puts the picture in the game's menu, just before whatever holds the description, so that draws over it.
        static bool PlaceInMenu()
        {
            if (nodeFailed) return false;
            try
            {
                // Read by name: the game's interface library is not among the build files.
                var inventory = GameObjects.Instance.inventory3D;
                var type = typeof(Inventory3D);
                var label = type.GetProperty("ItemDescription")?.GetValue(inventory) as Component;
                var imageProperty = type.GetProperty("CursorImage");
                var sample = imageProperty?.GetValue(inventory) as Component;
                if (label == null || sample == null) throw new Exception("menu parts not found");
                Component canvas = label.GetComponentInParent(Il2CppSystem.Type.GetType("UnityEngine.Canvas, UnityEngine.UIModule"));
                if (canvas == null) throw new Exception("no canvas");
                var branch = label.transform;
                while (branch.parent != null && branch.parent != canvas.transform) branch = branch.parent;

                if (node == null)
                {
                    node = new GameObject("BirdWingsIcon");
                    node.layer = branch.gameObject.layer;
                    var added = node.AddComponent(sample.GetIl2CppType());
                    var image = nodeImage = Activator.CreateInstance(imageProperty.PropertyType, new object[] { added.Pointer });
                    if (picture == null) picture = Icons.Menu();
                    imageProperty.PropertyType.GetProperty("texture").SetValue(image, picture);
                    imageProperty.PropertyType.GetProperty("raycastTarget")?.SetValue(image, false);
                    node.transform.SetParent(canvas.transform, false);
                    var wrapper = typeof(Inventory3D).GetProperty("rectCanvas")?.PropertyType;
                    var typed = wrapper != null ? Activator.CreateInstance(wrapper, new object[] { canvas.Pointer }) : null;
                    Plugin.Logger.LogInfo($"menu picture added under '{branch.name}', canvas '{canvas.name}' mode {wrapper?.GetProperty("renderMode")?.GetValue(typed)}");
                }
                node.SetActive(true);
                imageProperty.PropertyType.GetProperty("color")?.SetValue(nodeImage, new Color(1f, 1f, 1f, fade));
                int below = branch.GetSiblingIndex();
                int own = node.transform.GetSiblingIndex();
                if (own != below - 1) node.transform.SetSiblingIndex(own < below ? below - 1 : below);

                // The screen rectangle, projected onto the menu's own plane.
                var type2 = typeof(Inventory3D).GetProperty("rectCanvas").PropertyType;
                var view = Activator.CreateInstance(type2, new object[] { canvas.Pointer });
                int mode = Convert.ToInt32(type2.GetProperty("renderMode").GetValue(view));
                var camera = mode == 0 ? null : type2.GetProperty("worldCamera").GetValue(view) as Camera;
                var centre = new Vector3(area.center.x, Screen.height - area.center.y, 0f);
                var side = centre + Vector3.right * (area.width * 0.5f);
                if (camera != null)
                {
                    var plane = new Plane(branch.forward, branch.position);
                    var a = camera.ScreenPointToRay(centre);
                    var b = camera.ScreenPointToRay(side);
                    if (!plane.Raycast(a, out float da) || !plane.Raycast(b, out float db)) return false;
                    centre = a.GetPoint(da);
                    side = b.GetPoint(db);
                }
                var rect = node.GetComponent<RectTransform>();
                float size = 2f * Vector3.Distance(centre, side) / Mathf.Max(0.000001f, Mathf.Abs(canvas.transform.lossyScale.x));
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
                rect.sizeDelta = new Vector2(size, size);
                rect.localScale = Vector3.one;
                rect.localRotation = Quaternion.identity;
                rect.position = centre;
                return true;
            }
            catch (Exception e)
            {
                nodeFailed = true;
                HideNode();
                Plugin.Logger.LogWarning("Menu picture drawn on top instead: " + e);
                return false;
            }
        }

        static void HideNode()
        {
            if (node != null) node.SetActive(false);
        }

        // Another tab selected means the implant pictures are dimmed.
        static bool OnMarieTab()
        {
            var panel = GameObjects.Instance.inventory3D.inspectPanel;
            if (panel == null) return true;
            string now = $"tabs: implants={panel.AugOn} inspect={panel.InspectOn} journal={panel.LogOn} notes={panel.StandOn}";
            if (now != tabs) { tabs = now; if (Plugin.DebugLog.Value) Plugin.Logger.LogInfo(now); }
            return panel.AugOn || !(panel.InspectOn || panel.LogOn || panel.StandOn);
        }

        // Where the picture goes on screen: one step further along the row of default implants.
        static bool Place()
        {
            if (menu == null)
            {
                if (Time.unscaledTime < nextSearch) return false;
                nextSearch = Time.unscaledTime + 1f;
                menu = UnityEngine.Object.FindObjectOfType<AugSelect>();
                if (menu == null) return false;
            }
            var objects = GameObjects.Instance;
            var inventory = objects != null ? objects.inventory3D : null;
            var icons = menu.defaultAugIcons;
            if (inventory == null || !inventory.invOn || icons == null || icons.Length < 2) return false;
            var view = inventory.cam;
            var last = icons[icons.Length - 1];
            var before = icons[icons.Length - 2];
            if (view == null || !view.isActiveAndEnabled || last == null || before == null) return false;
            if (!last.enabled || !last.gameObject.activeInHierarchy) return false;
            var bounds = last.bounds;
            var at = bounds.center + (last.transform.position - before.transform.position);
            var centre = view.WorldToScreenPoint(at);
            var edge = view.WorldToScreenPoint(at + last.transform.right * bounds.extents.x);
            float radius = Vector2.Distance(new Vector2(centre.x, centre.y), new Vector2(edge.x, edge.y));
            if (centre.z <= 0f || radius < 1f) return false;
            area = new Rect(centre.x - radius, Screen.height - centre.y - radius, radius * 2f, radius * 2f);
            return true;
        }

        internal static void Draw()
        {
            if (!shown || failed || inMenu) return;
            if (picture == null) picture = Icons.Menu();
            if (style == null) style = new GUIStyle();
            style.normal.background = picture;
            GUI.Label(area, "", style);
        }
    }

    // Pictures are drawn as masks and coloured here with the colours the game's implant icons have on screen.
    internal static class Icons
    {
        internal static Texture2D Hud;

        internal static Texture2D Menu() => Paint("icon", new Color32(140, 169, 134, 255));

        internal static Texture2D Paint(string name, Color pale)
        {
            Color circle = new Color32(62, 91, 57, 255), black = new Color32(6, 12, 12, 255);
            var mask = Art.Bytes(name, 128, 128);
            var head = Art.Bytes("head", 96, 96);
            var ring = circle * 0.72f;
            var pixels = new Il2CppStructArray<Color32>(128 * 128);
            const float size = 68f;
            for (int i = 0; i < 128 * 128; i++)
            {
                float r = mask[i * 4] / 255f, g = mask[i * 4 + 1] / 255f, b = mask[i * 4 + 2] / 255f;
                var colour = circle * r + pale * g + ring * b + black * Mathf.Max(0f, 1f - r - g - b);
                colour.a = mask[i * 4 + 3] / 255f;
                float u = (i % 128 - 64f + size * 0.5f) / size, v = (i / 128 - 62f + size * 0.5f) / size;
                if (u >= 0f && v >= 0f && u < 1f && v < 1f)
                {
                    int j = ((int)(v * 96) * 96 + (int)(u * 96)) * 4;
                    float over = head[j + 3] / 255f, alpha = Mathf.Max(colour.a, over);
                    colour = Color.Lerp(colour, Color.Lerp(black, pale, head[j + 1] / 255f), over);
                    colour.a = alpha;
                }
                pixels[i] = colour;
            }
            var texture = new Texture2D(128, 128, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.Apply();
            texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return texture;
        }
    }

    // Picture in the top right corner while the wings are spread, under the game's own.
    internal static class ScreenIcon
    {
        static GUIStyle style;
        static AugSelect augs;

        internal static void Draw(PlayerMovement player)
        {
            if (Icons.Hud == null) Icons.Hud = Icons.Paint("hud", new Color32(137, 162, 131, 255));
            if (style == null) style = new GUIStyle();
            style.normal.background = Icons.Hud;
            if (augs == null) augs = player.augs;
            var active = augs != null ? augs.augsActive : null;
            int above = active != null ? active.Count : 0;
            float h = Screen.height, size = h * 0.066f;
            GUI.Label(new Rect(Screen.width - h * 0.0425f - size * 0.5f, h * (0.052f + 0.072f * above) - size * 0.5f, size, size), "", style);
        }
    }

    // The game's movement script turns her body with the camera, and it is off in flight.
    // Remember how she sat relative to the camera and keep it that way.
    internal static class Body
    {
        static float yaw;
        static Quaternion upper = Quaternion.identity;
        static bool hasUpper, animatorFailed;

        static Vector3 slotAt;
        static Quaternion slotTurn;
        static Transform slot, heldItem;
        static Vector3 heldAt;
        static Quaternion heldTurn;

        static Transform restPivot;
        static Quaternion restTurn;

        // First person turns her upper body with the camera; undo that for third person.
        internal static void Level(PlayerMovement player)
        {
            if (restPivot != null && restPivot == player.upperPivot) restPivot.localRotation = restTurn;
        }

        // Sprinting lowers the weapon, and the movement script that raises it again is off in flight.
        internal static void Raise(PlayerMovement player)
        {
            restPivot = player.upperPivot;
            if (restPivot != null) restTurn = restPivot.localRotation;
            player.IsSprinting = false;
            var item = player.playerShoot != null ? player.playerShoot.currentlyHeld : null;
            if (item != null && item == heldItem)
            {
                item.localPosition = heldAt;
                item.localRotation = heldTurn;
            }
            if (slot == null || slot != player.WeaponSlotPivot) return;
            slot.localPosition = slotAt;
            slot.localRotation = slotTurn;
        }

        internal static void Remember(PlayerMovement player)
        {
            var item = player.playerShoot != null ? player.playerShoot.currentlyHeld : null;
            if (item != null && !player.IsSprinting && player.IsOnGround && !player.playerShoot.ads)
            {
                heldItem = item;
                heldAt = item.localPosition;
                heldTurn = item.localRotation;
            }
            var pivotSlot = player.WeaponSlotPivot;
            if (pivotSlot != null && !player.IsSprinting && (player.playerShoot == null || !player.playerShoot.ads))
            {
                slot = pivotSlot;
                slotAt = slot.localPosition;
                slotTurn = slot.localRotation;
            }
            var cam = player.cameraTransform;
            if (cam == null) return;
            yaw = Mathf.DeltaAngle(cam.eulerAngles.y, player.transform.eulerAngles.y);
            var pivot = player.upperPivot;
            hasUpper = pivot != null;
            if (hasUpper) upper = Quaternion.Inverse(cam.rotation) * pivot.rotation;
        }

        internal static void Follow(PlayerMovement player)
        {
            // Tell the animator she is no longer running.
            if (!animatorFailed)
            {
                try { player.UpdateAnimator(0f); }
                catch (Exception e) { animatorFailed = true; Plugin.Logger.LogError("Animator update off: " + e); }
            }
            var cam = player.cameraTransform;
            var view = player.camPivot;
            if (cam == null || view == null) return;
            var rotation = cam.rotation;
            float heading = cam.eulerAngles.y;
            if (!cam.IsChildOf(player.transform)) player.transform.rotation = Quaternion.Euler(0f, heading + yaw, 0f);
            if (view.FirstPerson && hasUpper && player.upperPivot != null) player.upperPivot.rotation = rotation * upper;
        }
    }
}
