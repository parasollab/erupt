using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>
    /// Writes a bundle's meshes, textures and materials as assets under the environment's folder.
    /// Every asset has a path that follows from its name in the bundle and is updated in place
    /// when it exists, so importing the same environment again keeps the GUIDs the prefab and the
    /// scenes refer to.
    /// </summary>
    internal sealed class EnvironmentAssetWriter
    {
        public const string MeshFolder = "Meshes";
        public const string MaterialFolder = "Materials";
        public const string TextureFolder = "Textures";
        public const string DefaultMaterialName = "Default";

        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap");
        private static readonly int Metallic = Shader.PropertyToID("_Metallic");
        private static readonly int Smoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int MetallicGlossMap = Shader.PropertyToID("_MetallicGlossMap");
        private static readonly int OcclusionMap = Shader.PropertyToID("_OcclusionMap");
        private static readonly int Surface = Shader.PropertyToID("_Surface");

        private readonly EnvironmentBundle bundle;
        private readonly string folder;
        private readonly EnvironmentImportSettings settings;
        private readonly EnvironmentImportReport report;
        private readonly HashSet<string> written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        private readonly Dictionary<Mesh, bool> readableFlags = new Dictionary<Mesh, bool>();
        private Material[] materials = Array.Empty<Material>();
        private Material defaultMaterial;

        public EnvironmentAssetWriter(EnvironmentBundle bundle, string folder, EnvironmentImportSettings settings, EnvironmentImportReport report)
        {
            this.bundle = bundle;
            this.folder = folder;
            this.settings = settings;
            this.report = report;
        }

        /// <summary>The material asset for a bundle material index; the default material for -1.</summary>
        public Material MaterialFor(int index) => index >= 0 && index < materials.Length ? materials[index] : DefaultMaterial();

        // ---------------------------------------------------------------------------------
        // Meshes

        /// <summary>
        /// The mesh asset for a mesh of the bundle, created or updated in place. Meshes that are
        /// sent to the planning scene have to stay readable; the ones that are only drawn are
        /// not, which halves what they cost in memory on the headset.
        /// </summary>
        public Mesh WriteMesh(int index, string assetName, bool readable)
        {
            if (index < 0) return null;
            string path = $"{folder}/{MeshFolder}/{assetName}.asset";
            Mesh built = bundle.BuildMesh(index, assetName);
            built.name = assetName;

            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null)
            {
                EditorUtility.CopySerialized(built, existing);
                UnityEngine.Object.DestroyImmediate(built);
                built = existing;
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                AssetDatabase.CreateAsset(built, path);
            }

            readableFlags[built] = readable;
            SetReadable(built, readable);
            written.Add(path);
            return built;
        }

        /// <summary>
        /// Stores the readable flags again. Called once the objects that use the meshes are
        /// built: components can change the flag of a mesh they are given.
        /// </summary>
        public void ApplyReadableFlags()
        {
            foreach (KeyValuePair<Mesh, bool> entry in readableFlags)
                if (entry.Key != null) SetReadable(entry.Key, entry.Value);
        }

        private static void SetReadable(Mesh mesh, bool readable)
        {
            var serialized = new SerializedObject(mesh);
            SerializedProperty isReadable = serialized.FindProperty("m_IsReadable");
            if (isReadable != null && isReadable.boolValue != readable)
            {
                isReadable.boolValue = readable;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(mesh);
        }

        // ---------------------------------------------------------------------------------
        // Textures

        private Texture2D Texture(string relative, bool colour)
        {
            if (string.IsNullOrEmpty(relative)) return null;
            if (textures.TryGetValue(relative, out Texture2D known)) return known;

            string source = Path.Combine(bundle.Folder, relative);
            Texture2D texture = null;
            if (!File.Exists(source)) report.Warn($"The bundle names the texture '{relative}' but does not hold it.");
            else
            {
                string path = $"{folder}/{TextureFolder}/{Path.GetFileName(relative)}";
                texture = ImportTexture(path, File.ReadAllBytes(source), colour);
            }
            textures[relative] = texture;
            return texture;
        }

        private Texture2D ImportTexture(string path, byte[] bytes, bool colour)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            bool isNew = !File.Exists(path);
            if (isNew || !Same(File.ReadAllBytes(path), bytes)) File.WriteAllBytes(path, bytes);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            if (AssetImporter.GetAtPath(path) is TextureImporter importer)
            {
                // Settings are applied when the texture first arrives; what the user changes
                // afterwards (compression, size) survives a re-import of the environment.
                bool changed = false;
                if (importer.sRGBTexture != colour) { importer.sRGBTexture = colour; changed = true; }
                if (isNew)
                {
                    importer.maxTextureSize = Mathf.Max(32, settings.maxTextureSize);
                    importer.mipmapEnabled = true;
                    changed = true;
                }
                if (changed) importer.SaveAndReimport();
            }
            written.Add(path);
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (texture == null) report.Warn($"Unity could not import the texture '{path}'; the material is left without it.");
            return texture;
        }

        private static bool Same(byte[] a, byte[] b) => a.Length == b.Length && a.AsSpan().SequenceEqual(b);

        /// <summary>
        /// The mask the Universal pipeline's Lit shader reads (metallic in red, occlusion in
        /// green, smoothness in alpha), made from a simulator texture that packs occlusion,
        /// roughness and metallic into red, green and blue.
        /// </summary>
        private Texture2D MaskFromOrm(string relative)
        {
            string key = "mask:" + relative;
            if (textures.TryGetValue(key, out Texture2D known)) return known;

            Texture2D mask = null;
            string source = Path.Combine(bundle.Folder, relative);
            var orm = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                if (!File.Exists(source)) report.Warn($"The bundle names the texture '{relative}' but does not hold it.");
                else if (!orm.LoadImage(File.ReadAllBytes(source)))
                    report.Warn($"'{relative}' is not a PNG or JPEG file: its roughness and metallic channels are not used.");
                else
                {
                    Color32[] pixels = orm.GetPixels32();
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        Color32 p = pixels[i];
                        pixels[i] = new Color32(p.b, p.r, 0, (byte)(255 - p.g));
                    }
                    var packed = new Texture2D(orm.width, orm.height, TextureFormat.RGBA32, false, true);
                    packed.SetPixels32(pixels);
                    string path = $"{folder}/{TextureFolder}/{Path.GetFileNameWithoutExtension(relative)}_Mask.png";
                    mask = ImportTexture(path, packed.EncodeToPNG(), false);
                    UnityEngine.Object.DestroyImmediate(packed);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(orm);
            }
            textures[key] = mask;
            return mask;
        }

        // ---------------------------------------------------------------------------------
        // Materials

        public void WriteMaterials()
        {
            materials = new Material[bundle.materials.Length];
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DefaultMaterialName };
            for (int i = 0; i < bundle.materials.Length; i++)
            {
                BundleMaterial source = bundle.materials[i];
                string name = EnvironmentImportSettings.SafeName(string.IsNullOrEmpty(source.name) ? "material" : source.name);
                string unique = name;
                for (int n = 2; !names.Add(unique); n++) unique = $"{name}_{n}";
                materials[i] = WriteMaterial(unique, source);
            }
        }

        private Material DefaultMaterial()
        {
            if (defaultMaterial == null)
                defaultMaterial = WriteMaterial(DefaultMaterialName, new BundleMaterial { name = DefaultMaterialName, color = new[] { 0.5f, 0.5f, 0.5f, 1f } });
            return defaultMaterial;
        }

        private static Shader LitShader()
        {
            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
            Shader shader = pipeline != null ? pipeline.defaultShader : null;
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            return shader != null ? shader : Shader.Find("Standard");
        }

        private Material WriteMaterial(string name, BundleMaterial source)
        {
            string path = $"{folder}/{MaterialFolder}/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            Shader shader = LitShader();
            if (material == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                material = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(material, path);
            }
            else if (material.shader != shader) material.shader = shader;

            float[] c = source.color != null && source.color.Length >= 4 ? source.color : new[] { 0.8f, 0.8f, 0.8f, 1f };
            bool transparent = source.transparent && c[3] < 0.999f;
            // The bundle's colours are linear; a material's colour is entered in display space.
            var colour = new Color(c[0], c[1], c[2], 1f);
            if (PlayerSettings.colorSpace == ColorSpace.Linear) colour = colour.gamma;
            colour.a = transparent ? Mathf.Clamp01(c[3]) : 1f;

            Texture2D baseMap = Texture(source.baseColorTexture, true);
            Texture2D mask = string.IsNullOrEmpty(source.ormTexture) ? null : MaskFromOrm(source.ormTexture);

            if (material.HasProperty(BaseColor)) material.SetColor(BaseColor, colour);
            else material.color = colour;
            if (material.HasProperty(BaseMap)) material.SetTexture(BaseMap, baseMap);
            else material.mainTexture = baseMap;

            // With a mask the texture gives metallic and smoothness and the numbers scale them.
            if (material.HasProperty(Metallic)) material.SetFloat(Metallic, Mathf.Clamp01(source.metallic));
            if (material.HasProperty(Smoothness))
                material.SetFloat(Smoothness, mask != null ? 1f : Mathf.Clamp01(1f - source.roughness));
            if (material.HasProperty(MetallicGlossMap))
            {
                material.SetTexture(MetallicGlossMap, mask);
                if (mask != null) material.EnableKeyword("_METALLICSPECGLOSSMAP");
                else material.DisableKeyword("_METALLICSPECGLOSSMAP");
            }
            if (material.HasProperty(OcclusionMap))
            {
                material.SetTexture(OcclusionMap, mask);
                if (mask != null) material.EnableKeyword("_OCCLUSIONMAP");
                else material.DisableKeyword("_OCCLUSIONMAP");
            }

            if (material.HasProperty(Surface))
            {
                material.SetFloat(Surface, transparent ? 1f : 0f);
                material.SetOverrideTag("RenderType", transparent ? "Transparent" : "");
                material.SetFloat("_SrcBlend", (float)BlendMode.One);
                material.SetFloat("_DstBlend", transparent ? (float)BlendMode.OneMinusSrcAlpha : (float)BlendMode.Zero);
                material.SetFloat("_ZWrite", transparent ? 0f : 1f);
                if (transparent)
                {
                    material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                    material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    material.renderQueue = (int)RenderQueue.Transparent;
                }
                else
                {
                    material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    material.renderQueue = -1;
                }
            }

            EditorUtility.SetDirty(material);
            written.Add(path);
            return material;
        }

        // ---------------------------------------------------------------------------------
        // Leftovers

        /// <summary>
        /// Deletes the mesh, material and texture assets of an earlier import that this one did
        /// not write: bodies and materials that are no longer in the environment.
        /// </summary>
        public int RemoveStale()
        {
            int removed = 0;
            foreach (string sub in new[] { MeshFolder, MaterialFolder, TextureFolder })
            {
                string path = $"{folder}/{sub}";
                if (!AssetDatabase.IsValidFolder(path)) continue;
                foreach (string guid in AssetDatabase.FindAssets("", new[] { path }))
                {
                    string asset = AssetDatabase.GUIDToAssetPath(guid);
                    if (AssetDatabase.IsValidFolder(asset) || written.Contains(asset)) continue;
                    if (AssetDatabase.DeleteAsset(asset)) removed++;
                }
            }
            return removed;
        }
    }
}
