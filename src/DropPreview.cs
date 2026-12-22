using System;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeftHands
{
    internal static class DropPreview
    {
        private const float MaxDropDistance = 10f;
        private const float MinAxisExtent = 0.002f;
        private const int HitBufferSize = 64;

        private static readonly RaycastHit[] HitBuffer = new RaycastHit[HitBufferSize];
        private static readonly int[] AlwaysExcludedLayers = new int[]
        {
            1, // TransparentFX
            2, // Ignore Raycast
            4, // Water
            5  // UI
        };

        private static readonly FieldInfo PlayerWalkerField = AccessTools.Field(typeof(PlayerInteractable), "PlayerWalker");

        private static GameObject ghostRoot;
        private static InteractableItems ghostSourceItem;
        private static Material previewMaterial;
        private static Color appliedColor;
        private static bool hasAppliedColor;
        private static bool loggedShader;
        private static int playerLayer = -2;

        private sealed class RendererEntry
        {
            public Renderer Renderer;
            public Mesh Mesh;

            public RendererEntry(Renderer renderer, Mesh mesh)
            {
                Renderer = renderer;
                Mesh = mesh;
            }
        }

        public static void Hide()
        {
            if (ghostRoot != null && ghostRoot.activeSelf)
            {
                ghostRoot.SetActive(false);
            }
        }

        public static void Clear()
        {
            ghostSourceItem = null;
            if (ghostRoot != null)
            {
                UnityEngine.Object.Destroy(ghostRoot);
                ghostRoot = null;
            }
        }

        public static void Dispose()
        {
            Clear();
            if (previewMaterial != null)
            {
                UnityEngine.Object.Destroy(previewMaterial);
                previewMaterial = null;
            }

            hasAppliedColor = false;
        }

        public static void Update(InteractableItems item, PlayerInteractable player, bool show, ManualLogSource log)
        {
            if (!show || item == null)
            {
                Hide();
                return;
            }

            if (ghostSourceItem != item || ghostRoot == null)
            {
                RebuildGhost(item, log);
            }

            if (ghostRoot == null)
            {
                return;
            }

            EnsureMaterial(log);
            ApplyColorIfChanged(RotateConfig.DropPreviewColor.Value, RotateConfig.DropPreviewOpacity.Value);

            CharacterController playerCc;
            Transform playerBody = FindPlayerBody(player, out playerCc);
            float dropDistance;
            if (!TryFindDropDistance(item, playerBody, playerCc, out dropDistance))
            {
                Hide();
                return;
            }

            ghostRoot.transform.position = item.transform.position + Vector3.down * dropDistance;
            ghostRoot.transform.rotation = item.transform.rotation;
            ghostRoot.transform.localScale = item.transform.lossyScale;
            if (!ghostRoot.activeSelf)
            {
                ghostRoot.SetActive(true);
            }
        }

        private static void EnsureMaterial(ManualLogSource log)
        {
            if (previewMaterial != null)
            {
                return;
            }

            Shader shader = Shader.Find("Standard");
            bool isStandard = shader != null;
            if (shader == null)
            {
                shader = Shader.Find("Sprites/Default");
            }
            if (shader == null)
            {
                shader = Shader.Find("UI/Default");
            }
            if (shader == null)
            {
                shader = Shader.Find("Hidden/Internal-Colored");
            }

            if (!loggedShader && log != null)
            {
                loggedShader = true;
                log.LogInfo("DropPreview using shader: " + (shader != null ? shader.name : "missing"));
            }

            if (shader == null)
            {
                return;
            }

            previewMaterial = new Material(shader);
            previewMaterial.name = "DeftHands_DropPreviewMaterial";
            previewMaterial.hideFlags = HideFlags.HideAndDontSave;
            previewMaterial.renderQueue = (int)RenderQueue.Transparent;

            if (isStandard)
            {
                previewMaterial.SetOverrideTag("RenderType", "Transparent");
                previewMaterial.SetFloat("_Mode", 2f);
                previewMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                previewMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                previewMaterial.SetInt("_ZWrite", 0);
                previewMaterial.DisableKeyword("_ALPHATEST_ON");
                previewMaterial.EnableKeyword("_ALPHABLEND_ON");
                previewMaterial.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                previewMaterial.EnableKeyword("_EMISSION");
                previewMaterial.SetFloat("_Glossiness", 0.1f);
                previewMaterial.SetFloat("_Metallic", 0f);
            }

            hasAppliedColor = false;
        }

        private static void ApplyColorIfChanged(Color baseColor, float opacity)
        {
            if (previewMaterial == null)
            {
                return;
            }

            Color target = new Color(baseColor.r, baseColor.g, baseColor.b, Mathf.Clamp01(baseColor.a * opacity));
            if (hasAppliedColor && target == appliedColor)
            {
                return;
            }

            appliedColor = target;
            hasAppliedColor = true;

            if (previewMaterial.HasProperty("_Color"))
            {
                previewMaterial.SetColor("_Color", target);
            }

            if (previewMaterial.HasProperty("_EmissionColor"))
            {
                previewMaterial.SetColor("_EmissionColor", new Color(target.r * 0.45f, target.g * 0.45f, target.b * 0.45f, 1f));
            }
        }

        private static void RebuildGhost(InteractableItems item, ManualLogSource log)
        {
            Clear();
            EnsureMaterial(log);
            if (previewMaterial == null)
            {
                return;
            }

            Renderer[] renderers = item.GetComponentsInChildren<Renderer>(false);
            List<RendererEntry> valid = new List<RendererEntry>(renderers.Length);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled)
                {
                    continue;
                }

                Mesh mesh = null;
                if (r is MeshRenderer)
                {
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null)
                    {
                        mesh = mf.sharedMesh;
                    }
                }
                else
                {
                    SkinnedMeshRenderer smr = r as SkinnedMeshRenderer;
                    if (smr != null)
                    {
                        mesh = smr.sharedMesh;
                    }
                }

                if (mesh != null)
                {
                    valid.Add(new RendererEntry(r, mesh));
                }
            }

            if (valid.Count == 0)
            {
                return;
            }

            ghostSourceItem = item;
            ghostRoot = new GameObject("DeftHands_DropPreview");
            ghostRoot.hideFlags = HideFlags.HideAndDontSave;
            ghostRoot.SetActive(false);

            Dictionary<Transform, Transform> clones = new Dictionary<Transform, Transform>();
            clones.Add(item.transform, ghostRoot.transform);

            for (int i = 0; i < valid.Count; i++)
            {
                RendererEntry entry = valid[i];
                Transform targetTransform = GetOrCreateMirrorTransform(entry.Renderer.transform, item.transform, clones);
                if (targetTransform == null)
                {
                    continue;
                }

                MeshFilter mf = targetTransform.gameObject.GetComponent<MeshFilter>();
                if (mf == null)
                {
                    mf = targetTransform.gameObject.AddComponent<MeshFilter>();
                }
                mf.sharedMesh = entry.Mesh;

                MeshRenderer mr = targetTransform.gameObject.GetComponent<MeshRenderer>();
                if (mr == null)
                {
                    mr = targetTransform.gameObject.AddComponent<MeshRenderer>();
                }

                int subMeshCount = Math.Max(1, entry.Mesh.subMeshCount);
                Material[] mats = new Material[subMeshCount];
                for (int m = 0; m < subMeshCount; m++)
                {
                    mats[m] = previewMaterial;
                }

                mr.sharedMaterials = mats;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                mr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            }
        }

        private static Transform GetOrCreateMirrorTransform(
            Transform source,
            Transform sourceRoot,
            Dictionary<Transform, Transform> clones)
        {
            Transform existing;
            if (clones.TryGetValue(source, out existing))
            {
                return existing;
            }

            if (source.parent == null || source == sourceRoot)
            {
                return null;
            }

            Transform parentClone = GetOrCreateMirrorTransform(source.parent, sourceRoot, clones);
            if (parentClone == null)
            {
                return null;
            }

            GameObject go = new GameObject(source.name);
            go.hideFlags = HideFlags.HideAndDontSave;
            Transform clone = go.transform;
            clone.SetParent(parentClone, false);
            clone.localPosition = source.localPosition;
            clone.localRotation = source.localRotation;
            clone.localScale = source.localScale;
            clones.Add(source, clone);
            return clone;
        }

        private static Transform FindPlayerBody(PlayerInteractable player, out CharacterController playerCc)
        {
            playerCc = null;
            if (player == null)
            {
                return null;
            }

            if (playerLayer == -2)
            {
                playerLayer = LayerMask.NameToLayer("Player");
            }

            // Use the player's own controller/walker rather than transform.root so vehicles are never excluded.
            playerCc = player.GetComponentInParent<CharacterController>();
            if (playerCc != null)
            {
                return playerCc.transform;
            }

            if (PlayerWalkerField != null)
            {
                Transform walker = PlayerWalkerField.GetValue(player) as Transform;
                if (walker != null)
                {
                    return walker;
                }
            }

            Transform t = player.transform;
            while (t != null)
            {
                if (playerLayer >= 0 && t.gameObject.layer == playerLayer)
                {
                    return t;
                }

                t = t.parent;
            }

            return null;
        }

        private static int BuildLayerMask(int itemLayer)
        {
            int excluded = 0;
            for (int i = 0; i < AlwaysExcludedLayers.Length; i++)
            {
                excluded |= 1 << AlwaysExcludedLayers[i];
            }

            int mask = 0;
            if (itemLayer >= 0 && itemLayer < 32 && itemLayer != 2)
            {
                for (int layer = 0; layer < 32; layer++)
                {
                    if ((excluded & (1 << layer)) != 0)
                    {
                        continue;
                    }

                    if (!Physics.GetIgnoreLayerCollision(itemLayer, layer))
                    {
                        mask |= 1 << layer;
                    }
                }
            }

            if (mask == 0)
            {
                mask = Physics.DefaultRaycastLayers & ~excluded;
            }

            return mask;
        }

        private static bool TryFindDropDistance(
            InteractableItems item,
            Transform playerBody,
            CharacterController playerCc,
            out float bestDistance)
        {
            int mask = BuildLayerMask(item.gameObject.layer);
            bestDistance = float.MaxValue;
            bool castAny = false;

            if (item.itemCollider != null && item.itemCollider.enabled)
            {
                int hitCount = CastColliderDown(item.itemCollider, mask, HitBuffer);
                if (hitCount >= 0)
                {
                    castAny = true;
                    CollectClosestHit(hitCount, item.transform, playerBody, playerCc, ref bestDistance);
                }
            }

            if (!castAny)
            {
                Collider[] colliders = item.GetComponentsInChildren<Collider>(false);
                bool hasNonTriggerNamed = false;
                for (int i = 0; i < colliders.Length; i++)
                {
                    Collider c = colliders[i];
                    if (c != null && c.enabled && !IsTriggerNamed(c.gameObject.name))
                    {
                        hasNonTriggerNamed = true;
                        break;
                    }
                }

                for (int i = 0; i < colliders.Length; i++)
                {
                    Collider c = colliders[i];
                    if (c == null || !c.enabled)
                    {
                        continue;
                    }

                    if (hasNonTriggerNamed && IsTriggerNamed(c.gameObject.name))
                    {
                        continue;
                    }

                    int hitCount = CastColliderDown(c, mask, HitBuffer);
                    if (hitCount < 0)
                    {
                        continue;
                    }

                    castAny = true;
                    CollectClosestHit(hitCount, item.transform, playerBody, playerCc, ref bestDistance);
                }
            }

            Bounds bounds;
            if (!castAny && TryGetBounds(item.gameObject, out bounds))
            {
                Vector3 half = new Vector3(
                    Mathf.Max(bounds.extents.x, MinAxisExtent),
                    Mathf.Max(bounds.extents.y, MinAxisExtent),
                    Mathf.Max(bounds.extents.z, MinAxisExtent));
                int hitCount = Physics.BoxCastNonAlloc(
                    bounds.center,
                    half,
                    Vector3.down,
                    HitBuffer,
                    Quaternion.identity,
                    MaxDropDistance,
                    mask,
                    QueryTriggerInteraction.Ignore);
                CollectClosestHit(hitCount, item.transform, playerBody, playerCc, ref bestDistance);
            }

            return bestDistance < float.MaxValue;
        }

        private static bool IsTriggerNamed(string name)
        {
            return !string.IsNullOrEmpty(name)
                && name.IndexOf("trigger", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int CastColliderDown(Collider collider, int mask, RaycastHit[] buffer)
        {
            Transform t = collider.transform;
            Vector3 lossy = AbsVector(t.lossyScale);

            BoxCollider box = collider as BoxCollider;
            if (box != null)
            {
                Vector3 center = t.TransformPoint(box.center);
                Vector3 half = Vector3.Scale(box.size * 0.5f, lossy);
                half.x = Mathf.Max(half.x, MinAxisExtent);
                half.y = Mathf.Max(half.y, MinAxisExtent);
                half.z = Mathf.Max(half.z, MinAxisExtent);
                return Physics.BoxCastNonAlloc(center, half, Vector3.down, buffer, t.rotation, MaxDropDistance, mask, QueryTriggerInteraction.Ignore);
            }

            SphereCollider sphere = collider as SphereCollider;
            if (sphere != null)
            {
                Vector3 center = t.TransformPoint(sphere.center);
                float maxScale = Mathf.Max(lossy.x, Mathf.Max(lossy.y, lossy.z));
                float radius = Mathf.Max(sphere.radius * maxScale, MinAxisExtent);
                return Physics.SphereCastNonAlloc(center, radius, Vector3.down, buffer, MaxDropDistance, mask, QueryTriggerInteraction.Ignore);
            }

            CapsuleCollider capsule = collider as CapsuleCollider;
            if (capsule != null)
            {
                Vector3 center = t.TransformPoint(capsule.center);
                Vector3 axis;
                float axisScale;
                float radialScale;
                if (capsule.direction == 0)
                {
                    axis = t.right;
                    axisScale = lossy.x;
                    radialScale = Mathf.Max(lossy.y, lossy.z);
                }
                else if (capsule.direction == 2)
                {
                    axis = t.forward;
                    axisScale = lossy.z;
                    radialScale = Mathf.Max(lossy.x, lossy.y);
                }
                else
                {
                    axis = t.up;
                    axisScale = lossy.y;
                    radialScale = Mathf.Max(lossy.x, lossy.z);
                }

                float radius = Mathf.Max(capsule.radius * radialScale, MinAxisExtent);
                float halfLength = Mathf.Max(0f, capsule.height * 0.5f * axisScale - radius);
                Vector3 p0 = center + axis * halfLength;
                Vector3 p1 = center - axis * halfLength;
                return Physics.CapsuleCastNonAlloc(p0, p1, radius, Vector3.down, buffer, MaxDropDistance, mask, QueryTriggerInteraction.Ignore);
            }

            MeshCollider mc = collider as MeshCollider;
            if (mc != null && mc.sharedMesh != null)
            {
                Bounds local = mc.sharedMesh.bounds;
                Vector3 center = t.TransformPoint(local.center);
                Vector3 half = Vector3.Scale(local.extents, lossy);
                half.x = Mathf.Max(half.x, MinAxisExtent);
                half.y = Mathf.Max(half.y, MinAxisExtent);
                half.z = Mathf.Max(half.z, MinAxisExtent);
                return Physics.BoxCastNonAlloc(center, half, Vector3.down, buffer, t.rotation, MaxDropDistance, mask, QueryTriggerInteraction.Ignore);
            }

            return -1;
        }

        private static void CollectClosestHit(
            int hitCount,
            Transform itemRoot,
            Transform playerBody,
            CharacterController playerCc,
            ref float bestDistance)
        {
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = HitBuffer[i];
                Collider col = hit.collider;
                if (col == null)
                {
                    continue;
                }

                if (col.transform.IsChildOf(itemRoot))
                {
                    continue;
                }

                if (playerCc != null && col == playerCc)
                {
                    continue;
                }

                if (playerBody != null && col.transform.IsChildOf(playerBody))
                {
                    continue;
                }

                // PhysX reports initial overlap as distance 0 with zero point.
                if (hit.distance == 0f && hit.point == Vector3.zero)
                {
                    continue;
                }

                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                }
            }
        }

        private static Vector3 AbsVector(Vector3 v)
        {
            return new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        }

        private static bool TryGetBounds(GameObject item, out Bounds bounds)
        {
            Renderer[] renderers = item.GetComponentsInChildren<Renderer>(false);
            bool any = false;
            bounds = new Bounds();
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled || (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)))
                {
                    continue;
                }

                if (!any)
                {
                    bounds = r.bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(r.bounds);
                }
            }

            return any;
        }
    }
}
