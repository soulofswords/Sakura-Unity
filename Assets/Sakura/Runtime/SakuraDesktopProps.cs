using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Sakura.Unity
{
    internal sealed class SakuraDesktopProps : IDisposable
    {
        private const int AvatarLayer = 30;
        private GameObject book, cup, phone, turningPage;
        private readonly List<Object> assets = new();
        private bool disposed;

        internal void SetBook(Vector3 worldPosition, Quaternion worldRotation, float modelHeight, float pageTurn)
        {
            if (disposed) return;
            if (book == null) CreateBook();
            Show(book, worldPosition, worldRotation, modelHeight);
            bool turning = pageTurn > .005f && pageTurn < .995f;
            if (turningPage.activeSelf != turning) turningPage.SetActive(turning);
            if (turning) turningPage.transform.localRotation = Quaternion.AngleAxis(180f * pageTurn, Vector3.forward);
        }

        internal void SetCup(Vector3 worldPosition, Quaternion worldRotation, float modelHeight)
        {
            if (disposed) return;
            if (cup == null) CreateCup();
            Show(cup, worldPosition, worldRotation, modelHeight);
        }

        internal void SetPhone(Vector3 worldPosition, Quaternion worldRotation, float modelHeight)
        {
            if (disposed) return;
            if (phone == null) CreatePhone();
            Show(phone, worldPosition, worldRotation, modelHeight);
        }

        internal void Hide()
        {
            HideOther(book, null);
            HideOther(cup, null);
            HideOther(phone, null);
        }

        private static void HideOther(GameObject item, GameObject active)
        {
            if (item != null && item != active && item.activeSelf) item.SetActive(false);
        }

        private void Show(GameObject item, Vector3 position, Quaternion rotation, float height)
        {
            HideOther(book, item);
            HideOther(cup, item);
            HideOther(phone, item);
            item.transform.SetPositionAndRotation(position, rotation);
            item.transform.localScale = Vector3.one * Mathf.Max(.01f, height);
            if (!item.activeSelf) item.SetActive(true);
        }

        private void CreateBook()
        {
            var palette = Palette(new Color32(113, 51, 81, 255), new Color32(246, 223, 185, 255),
                new Color32(104, 73, 70, 255), new Color32(213, 161, 80, 255));
            var shape = new Shape(palette.Length);
            // The spine runs along Z. The open sides are each 0.13 of the character's height.
            shape.Box(new Vector3(-.14f, -.017f, -.097f), new Vector3(.14f, -.008f, .097f), 0);
            shape.Box(new Vector3(-.13f, -.008f, -.091f), new Vector3(-.006f, .008f, .091f), 1);
            shape.Box(new Vector3(.006f, -.008f, -.091f), new Vector3(.13f, .008f, .091f), 1);
            shape.Box(new Vector3(-.004f, -.008f, -.093f), new Vector3(.004f, .002f, .093f), 3);
            AddPageLines(shape, -.117f, -.024f, .0085f);
            AddPageLines(shape, .021f, .113f, .0085f);
            book = Create("Sakura desktop book", shape, palette);

            var leaf = new Shape(palette.Length);
            leaf.Box(new Vector3(.001f, -.0005f, -.089f), new Vector3(.125f, .0005f, .089f), 1);
            AddPageLines(leaf, .020f, .110f, .001f);
            turningPage = Create("Turning page", leaf, palette);
            turningPage.transform.SetParent(book.transform, false);
            turningPage.transform.localPosition = Vector3.up * .009f;
            turningPage.SetActive(false);
        }

        private static void AddPageLines(Shape shape, float left, float right, float y)
        {
            for (int row = 0; row < 7; row++)
            {
                float z = .054f - .018f * row;
                float end = row % 3 == 2 ? Mathf.Lerp(left, right, .65f) : right;
                shape.Quad(new Vector3(left, y, z), new Vector3(left, y, z + .0026f),
                    new Vector3(end, y, z + .0026f), new Vector3(end, y, z), 2);
            }
        }

        private void CreateCup()
        {
            var palette = Palette(new Color32(190, 108, 134, 255), new Color32(252, 221, 229, 255),
                new Color32(90, 49, 31, 255));
            var shape = new Shape(palette.Length);
            const int segments = 20;
            for (int i = 0; i < segments; i++)
            {
                float a = Mathf.PI * 2 * i / segments;
                float b = Mathf.PI * 2 * (i + 1) / segments;
                Vector3 bottomA = Rim(a, .029f, -.045f), bottomB = Rim(b, .029f, -.045f);
                Vector3 outsideA = Rim(a, .043f, .045f), outsideB = Rim(b, .043f, .045f);
                Vector3 insideA = Rim(a, .037f, .045f), insideB = Rim(b, .037f, .045f);
                Vector3 drinkA = Rim(a, .034f, .029f), drinkB = Rim(b, .034f, .029f);
                shape.Quad(bottomA, outsideA, outsideB, bottomB, 0);
                shape.Quad(outsideA, insideA, insideB, outsideB, 1);
                shape.Quad(insideA, drinkA, drinkB, insideB, 1);
                shape.Triangle(Vector3.down * .045f, bottomA, bottomB, 0);
                shape.Triangle(Vector3.up * .029f, drinkB, drinkA, 2);
            }
            AddCupHandle(shape);
            cup = Create("Sakura desktop mug", shape, palette);
        }

        private static Vector3 Rim(float angle, float radius, float y) =>
            new(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * radius);

        private static void AddCupHandle(Shape shape)
        {
            const int segments = 12, ring = 6;
            Vector3 Point(int section, int side)
            {
                float a = Mathf.PI * 2 * section / segments, b = Mathf.PI * 2 * side / ring;
                return new Vector3(.044f + Mathf.Cos(a) * (.024f + .006f * Mathf.Cos(b)),
                    Mathf.Sin(a) * (.027f + .006f * Mathf.Cos(b)), Mathf.Sin(b) * .006f);
            }
            for (int i = 0; i < segments; i++)
                for (int j = 0; j < ring; j++)
                    shape.Quad(Point(i, j), Point(i + 1, j), Point(i + 1, j + 1), Point(i, j + 1), 0);
        }

        private void CreatePhone()
        {
            var palette = Palette(new Color32(43, 33, 61, 255), new Color32(109, 177, 216, 255),
                new Color32(232, 242, 255, 255), new Color32(216, 122, 168, 255));
            var shape = new Shape(palette.Length);
            shape.Box(new Vector3(-.0275f, -.045f, -.005f), new Vector3(.0275f, .045f, .005f), 0);
            shape.Box(new Vector3(-.023f, -.039f, .005f), new Vector3(.023f, .039f, .006f), 1);
            shape.Box(new Vector3(-.008f, .034f, .006f), new Vector3(.008f, .039f, .0065f), 0);
            shape.Box(new Vector3(-.017f, .022f, .006f), new Vector3(.014f, .027f, .0065f), 3);
            shape.Box(new Vector3(-.017f, .007f, .006f), new Vector3(.017f, .011f, .0065f), 2);
            shape.Box(new Vector3(-.017f, -.002f, .006f), new Vector3(.009f, .002f, .0065f), 2);
            shape.Box(new Vector3(-.017f, -.011f, .006f), new Vector3(.015f, -.007f, .0065f), 2);
            shape.Box(new Vector3(-.010f, -.033f, .006f), new Vector3(.010f, -.030f, .0065f), 2);
            shape.Box(new Vector3(-.020f, .021f, -.007f), new Vector3(-.009f, .035f, -.005f), 3);
            shape.Box(new Vector3(-.018f, .026f, -.008f), new Vector3(-.012f, .032f, -.007f), 0);
            phone = Create("Sakura desktop phone", shape, palette);
        }

        private Material[] Palette(params Color32[] colors)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Resources.Load<Material>("Sakura/PmxToon").shader;
            var materials = new Material[colors.Length];
            for (int i = 0; i < colors.Length; i++)
            {
                var material = new Material(shader) { name = "Desktop prop material", hideFlags = HideFlags.DontSave };
                material.color = colors[i];
                if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", .28f);
                assets.Add(material);
                materials[i] = material;
            }
            return materials;
        }

        private GameObject Create(string name, Shape shape, Material[] materials)
        {
            var mesh = shape.Build(name);
            assets.Add(mesh);
            var item = new GameObject(name) { layer = AvatarLayer, hideFlags = HideFlags.DontSave };
            item.SetActive(false);
            item.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = item.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return item;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Hide();
            if (book != null) Object.Destroy(book);
            if (cup != null) Object.Destroy(cup);
            if (phone != null) Object.Destroy(phone);
            foreach (var asset in assets) if (asset != null) Object.Destroy(asset);
            assets.Clear();
        }

        private sealed class Shape
        {
            private readonly List<Vector3> vertices = new();
            private readonly List<int>[] triangles;

            internal Shape(int surfaces)
            {
                triangles = new List<int>[surfaces];
                for (int i = 0; i < surfaces; i++) triangles[i] = new List<int>();
            }

            internal void Triangle(Vector3 a, Vector3 b, Vector3 c, int surface)
            {
                int start = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                triangles[surface].Add(start);
                triangles[surface].Add(start + 1);
                triangles[surface].Add(start + 2);
            }

            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int surface)
            {
                Triangle(a, b, c, surface);
                Triangle(a, c, d, surface);
            }

            internal void Box(Vector3 min, Vector3 max, int surface)
            {
                var b = new Vector3(max.x, min.y, min.z);
                var c = new Vector3(max.x, min.y, max.z);
                var d = new Vector3(min.x, min.y, max.z);
                var e = new Vector3(min.x, max.y, min.z);
                var f = new Vector3(max.x, max.y, min.z);
                var h = new Vector3(min.x, max.y, max.z);
                Quad(min, b, c, d, surface);
                Quad(e, h, max, f, surface);
                Quad(min, e, f, b, surface);
                Quad(d, c, max, h, surface);
                Quad(min, d, h, e, surface);
                Quad(b, f, max, c, surface);
            }

            internal Mesh Build(string name)
            {
                var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave, subMeshCount = triangles.Length };
                mesh.SetVertices(vertices);
                for (int i = 0; i < triangles.Length; i++) mesh.SetTriangles(triangles[i], i, false);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                return mesh;
            }
        }
    }
}
