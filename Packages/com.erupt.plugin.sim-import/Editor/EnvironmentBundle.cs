using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Erupt.Plugins.SimImport.Editor
{
    // The classes below mirror environment.json (see Documentation~/sim-import.md). Everything in
    // the file is in the simulator's frame: right-handed, Z up, metres, quaternions [x, y, z, w].
    // SimConversion turns that into Unity's.

    [Serializable]
    public class BundleSource
    {
        public string kind = "";
        public string file = "";
        public string generator = "";
    }

    [Serializable]
    public class BundleMaterial
    {
        public string name = "";
        /// <summary>Linear RGBA.</summary>
        public float[] color = { 0.8f, 0.8f, 0.8f, 1f };
        public float metallic;
        public float roughness = 0.5f;
        /// <summary>Paths relative to the bundle folder; empty for none.</summary>
        public string baseColorTexture = "";
        /// <summary>Occlusion (R), roughness (G), metallic (B).</summary>
        public string ormTexture = "";
        public bool transparent;
    }

    [Serializable]
    public class BundleSubmesh
    {
        public int indexOffset;
        public int indexCount;
        /// <summary>Index into the bundle's materials; -1 for none.</summary>
        public int material = -1;
    }

    [Serializable]
    public class BundleMesh
    {
        public string name = "";
        public int vertexCount;
        public int positionOffset;
        public int normalOffset = -1;
        public int uvOffset = -1;
        public BundleSubmesh[] submeshes = Array.Empty<BundleSubmesh>();
    }

    [Serializable]
    public class BundlePrimitive
    {
        /// <summary>box | sphere | cylinder (along its local Z).</summary>
        public string shape = "";
        /// <summary>Full extents along X, Y, Z; a sphere's diameter three times; a cylinder's diameter twice and its height.</summary>
        public float[] size = { 1f, 1f, 1f };
        public float[] position = { 0f, 0f, 0f };
        public float[] rotation = { 0f, 0f, 0f, 1f };
    }

    [Serializable]
    public class BundleBody
    {
        public string id = "";
        public string name = "";
        public string sourcePath = "";
        /// <summary>static | movable | ground.</summary>
        public string role = "static";
        public float[] position = { 0f, 0f, 0f };
        public float[] rotation = { 0f, 0f, 0f, 1f };
        public int visualMesh = -1;
        public int collisionMesh = -1;
        public int hullMesh = -1;
        public BundlePrimitive[] primitives = Array.Empty<BundlePrimitive>();
        /// <summary>Name of the robot this is left-over geometry of (a mobile base); empty otherwise.</summary>
        public string robot = "";

        public bool HasCollision => collisionMesh >= 0 || (primitives != null && primitives.Length > 0);
    }

    [Serializable]
    public class BundleLink
    {
        public string name = "";
        public string sourcePath = "";
        public float[] position = { 0f, 0f, 0f };
        public float[] rotation = { 0f, 0f, 0f, 1f };
    }

    [Serializable]
    public class BundleJoint
    {
        public string name = "";
        public string type = "";
        public string parent = "";
        public string child = "";
        public float position;
        public bool hasPosition;
    }

    [Serializable]
    public class BundleArm
    {
        public string name = "";
        public string baseLink = "";
        public string tipLink = "";
        public string[] joints = Array.Empty<string>();
    }

    [Serializable]
    public class BundleRobot
    {
        public string name = "";
        public string sourcePath = "";
        public BundleLink[] links = Array.Empty<BundleLink>();
        public BundleJoint[] joints = Array.Empty<BundleJoint>();
        public BundleArm[] arms = Array.Empty<BundleArm>();

        public BundleLink Link(string linkName)
        {
            foreach (BundleLink link in links)
                if (link.name == linkName) return link;
            return null;
        }

        public BundleArm Arm(string armName)
        {
            foreach (BundleArm arm in arms)
                if (arm.name == armName) return arm;
            return null;
        }
    }

    /// <summary>
    /// An environment bundle: the folder the Python converter of this package writes
    /// (<c>environment.json</c>, <c>meshes.bin</c>, <c>textures/</c>). It is read once, at import
    /// time; nothing loads it at runtime, and after the import the prefab and the scene are the
    /// only description of the environment.
    /// </summary>
    [Serializable]
    public class EnvironmentBundle
    {
        public const string FormatName = "erupt-environment";
        public const int FormatVersion = 1;
        public const string JsonFile = "environment.json";

        public string format = "";
        public int version;
        public string name = "";
        public BundleSource source = new BundleSource();
        public string meshFile = "meshes.bin";
        public int meshByteLength;
        public BundleMaterial[] materials = Array.Empty<BundleMaterial>();
        public BundleMesh[] meshes = Array.Empty<BundleMesh>();
        public BundleBody[] bodies = Array.Empty<BundleBody>();
        public BundleRobot[] robots = Array.Empty<BundleRobot>();
        public string[] warnings = Array.Empty<string>();

        /// <summary>The bundle folder.</summary>
        [NonSerialized] public string Folder = "";
        [NonSerialized] private byte[] data = Array.Empty<byte>();

        /// <summary>True for a folder that holds a bundle's JSON file.</summary>
        public static bool IsBundle(string folder) =>
            !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, JsonFile));

        /// <summary>
        /// Reads a bundle folder. Null when it is not a bundle this version reads, or when its
        /// files do not agree with each other; <paramref name="error"/> says which.
        /// </summary>
        public static EnvironmentBundle Load(string folder, out string error)
        {
            error = null;
            string json = Path.Combine(folder ?? "", JsonFile);
            if (!File.Exists(json))
            {
                error = $"No {JsonFile} in '{folder}': not an environment bundle.";
                return null;
            }

            var bundle = new EnvironmentBundle();
            try { JsonUtility.FromJsonOverwrite(File.ReadAllText(json), bundle); }
            catch (ArgumentException e)
            {
                error = $"{json} is not valid JSON: {e.Message}";
                return null;
            }
            if (bundle.format != FormatName)
            {
                error = $"{json} is not an ERUPT environment bundle (format '{bundle.format}').";
                return null;
            }
            if (bundle.version != FormatVersion)
            {
                error = $"{json} is bundle version {bundle.version}; this importer reads version {FormatVersion}. " +
                        "Convert the environment again with the converter of this package.";
                return null;
            }

            bundle.Folder = folder;
            string binary = Path.Combine(folder, bundle.meshFile ?? "");
            if (bundle.meshes.Length > 0)
            {
                if (!File.Exists(binary))
                {
                    error = $"The bundle's mesh file '{binary}' is missing.";
                    return null;
                }
                bundle.data = File.ReadAllBytes(binary);
                if (bundle.data.Length != bundle.meshByteLength)
                {
                    error = $"'{binary}' is {bundle.data.Length} bytes long; {JsonFile} says {bundle.meshByteLength}. The bundle was not copied whole.";
                    return null;
                }
            }

            error = bundle.Check();
            return error == null ? bundle : null;
        }

        // Every index and offset in the JSON points at something that exists.
        private string Check()
        {
            for (int m = 0; m < meshes.Length; m++)
            {
                BundleMesh mesh = meshes[m];
                if (mesh.vertexCount <= 0) return $"Mesh {m} ('{mesh.name}') has no vertices.";
                if (!Fits(mesh.positionOffset, mesh.vertexCount * 12L)) return $"Mesh {m} ('{mesh.name}'): its positions lie outside the mesh file.";
                if (mesh.normalOffset >= 0 && !Fits(mesh.normalOffset, mesh.vertexCount * 12L)) return $"Mesh {m} ('{mesh.name}'): its normals lie outside the mesh file.";
                if (mesh.uvOffset >= 0 && !Fits(mesh.uvOffset, mesh.vertexCount * 8L)) return $"Mesh {m} ('{mesh.name}'): its texture coordinates lie outside the mesh file.";
                foreach (BundleSubmesh sub in mesh.submeshes)
                {
                    if (sub.indexCount % 3 != 0 || !Fits(sub.indexOffset, sub.indexCount * 4L)) return $"Mesh {m} ('{mesh.name}'): a triangle list lies outside the mesh file.";
                    if (sub.material >= materials.Length) return $"Mesh {m} ('{mesh.name}') names material {sub.material}; there are {materials.Length}.";
                }
            }
            foreach (BundleBody body in bodies)
            {
                if (string.IsNullOrEmpty(body.id)) return "A body has no id.";
                foreach (int mesh in new[] { body.visualMesh, body.collisionMesh, body.hullMesh })
                    if (mesh >= meshes.Length) return $"Body '{body.id}' names mesh {mesh}; there are {meshes.Length}.";
                if (body.position.Length != 3 || body.rotation.Length != 4) return $"Body '{body.id}' has a malformed pose.";
                foreach (BundlePrimitive primitive in body.primitives)
                    if (primitive.size.Length != 3 || primitive.position.Length != 3 || primitive.rotation.Length != 4)
                        return $"Body '{body.id}' has a malformed primitive.";
            }
            return null;
        }

        private bool Fits(int offset, long length) => offset >= 0 && offset + length <= data.Length;

        /// <summary>
        /// Builds mesh <paramref name="index"/> as a Unity mesh, in Unity's axes (the simulator's
        /// x, z, y) with the winding turned to match: a swap of two axes mirrors the mesh.
        /// Null for an index of -1.
        /// </summary>
        public Mesh BuildMesh(int index, string meshName)
        {
            if (index < 0) return null;
            BundleMesh source = meshes[index];
            int count = source.vertexCount;

            var mesh = new Mesh { name = meshName };
            if (count > 65535) mesh.indexFormat = IndexFormat.UInt32;

            mesh.vertices = Vectors(source.positionOffset, count);
            if (source.normalOffset >= 0) mesh.normals = Vectors(source.normalOffset, count);
            if (source.uvOffset >= 0)
            {
                var floats = new float[count * 2];
                Buffer.BlockCopy(data, source.uvOffset, floats, 0, count * 8);
                var uvs = new Vector2[count];
                for (int i = 0; i < count; i++) uvs[i] = new Vector2(floats[2 * i], floats[2 * i + 1]);
                mesh.uv = uvs;
            }

            mesh.subMeshCount = Mathf.Max(1, source.submeshes.Length);
            for (int s = 0; s < source.submeshes.Length; s++)
            {
                BundleSubmesh sub = source.submeshes[s];
                var raw = new uint[sub.indexCount];
                Buffer.BlockCopy(data, sub.indexOffset, raw, 0, sub.indexCount * 4);
                var triangles = new int[sub.indexCount];
                for (int t = 0; t < sub.indexCount; t += 3)
                {
                    if (raw[t] >= count || raw[t + 1] >= count || raw[t + 2] >= count)
                        throw new InvalidDataException($"Mesh '{source.name}' has a triangle that names a vertex it does not have.");
                    triangles[t] = (int)raw[t];
                    triangles[t + 1] = (int)raw[t + 2];
                    triangles[t + 2] = (int)raw[t + 1];
                }
                mesh.SetTriangles(triangles, s, false);
            }

            if (source.normalOffset < 0) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private Vector3[] Vectors(int offset, int count)
        {
            var floats = new float[count * 3];
            Buffer.BlockCopy(data, offset, floats, 0, count * 12);
            var vectors = new Vector3[count];
            for (int i = 0; i < count; i++)
                vectors[i] = new Vector3(floats[3 * i], floats[3 * i + 2], floats[3 * i + 1]);
            return vectors;
        }

        /// <summary>Number of triangles of mesh <paramref name="index"/>; 0 for -1.</summary>
        public int TriangleCount(int index)
        {
            if (index < 0) return 0;
            int indices = 0;
            foreach (BundleSubmesh sub in meshes[index].submeshes) indices += sub.indexCount;
            return indices / 3;
        }

        public BundleRobot Robot(string robotName)
        {
            foreach (BundleRobot robot in robots)
                if (robot.name == robotName) return robot;
            return null;
        }
    }
}
