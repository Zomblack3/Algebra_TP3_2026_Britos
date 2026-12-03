using UnityEngine;
using System.Collections.Generic;

public static class ManualMath
{
    public static Vector3 CrossProduct(Vector3 p1, Vector3 p2)
    {
        return new Vector3(p1.y * p2.z - p1.z * p2.y, p1.z * p2.x - p1.x * p2.z, p1.x * p2.y - p1.y * p2.x);
    }

    public static float DotProduct(Vector3 p1, Vector3 p2)
    {
        return p1.x * p2.x + p1.y * p2.y + p1.z * p2.z;
    }

    public static Vector3 Normal(Vector3 p)
    {
        float distancia = Mathf.Sqrt(p.x * p.x + p.y * p.y + p.z * p.z);

        return new Vector3(p.x / distancia, p.y / distancia, p.z / distancia);
    }
}

public struct ManualPlane
{
    public Vector3 normal;
    public float distance; // plano: dot(normal, p) + distance = 0

    public ManualPlane(Vector3 normal, float distance)
    {
        this.normal = normal;
        this.distance = distance;
    }

    public float GetSignedDistance(Vector3 point)
    {
        return ManualMath.DotProduct(normal, point) + distance;
    }

    public ManualPlane Flipped()
    {
        return new ManualPlane(-normal, -distance);
    }

    public bool IsCoplanar(ManualPlane other, float epsilon = 0.0001f)
    {
        return ManualMath.DotProduct(normal, other.normal) > 1f - epsilon
            && Mathf.Abs(distance - other.distance) < epsilon;
    }
}

public class Grid : MonoBehaviour
{
    private class MeshData
    {
        public Transform meshTransform; // transform del objeto que tiene el MeshFilter
        public Vector3[] vertices;      // espacio local
        public int[] indices;
        public Vector3 center;          // centro en espacio local
    }

    private struct DebugTriangle
    {
        public Vector3 a, b, c;
        public Vector3 normal;   // ya orientada hacia el centro
        public bool flipped;     // true si hubo que darla vuelta
        public bool discarded;   // true si se descartó por coplanar
    }

    private struct PairState
    {
        public int a, b;
        public bool aabb;
        public bool collision;
    }

    [Header("Grilla")]
    [SerializeField] private Vector3Int size = new Vector3Int(40, 40, 40);
    [SerializeField] private float spacing = 0.25f;
    [SerializeField] private float pointSize = 0.03f;

    [Header("Modelos 3D")]
    [SerializeField] private List<GameObject> objs = new List<GameObject>();
    [SerializeField] private bool onlyControlledObject = false; // true: solo el objeto en control contra el resto

    [Header("Notificación en pantalla")]
    [SerializeField] private bool showOnScreen = true;

    [Header("Debug visual (Gizmos)")]
    [SerializeField] private bool showDebug = true;
    [SerializeField] private bool drawGrid = true;
    [SerializeField] private int gridDrawStep = 4;          // dibuja 1 de cada N puntos por eje
    [SerializeField] private bool drawTriangles = true;     // un plano por triángulo
    [SerializeField] private bool drawDiscarded = false;    // triángulos cuyo plano se descartó por coplanar
    [SerializeField] private bool drawNormals = true;       // normales orientadas al centro
    [SerializeField] private bool drawCenters = true;       // centro de cada modelo
    [SerializeField] private bool drawAABB = true;          // bounding box y resultado
    [SerializeField] private bool highlightPoints = true;   // puntos de la grilla dentro de ambos modelos
    [SerializeField] private float normalLength = 1f;
    [SerializeField] private float markerSize = 0.1f;

    private int InControl => Movement.inControl;

    public List<Vector3> points = new List<Vector3>();

    private Vector3 gridOrigin;
    private Vector3 gridMin;
    private Vector3 gridMax;

    // Datos por objeto (mismo índice que objs)
    private readonly List<MeshData> meshes = new List<MeshData>();
    private Vector3[][] worldVertices = new Vector3[0][];
    private Vector3[] aabbMin = new Vector3[0];
    private Vector3[] aabbMax = new Vector3[0];
    private readonly List<List<ManualPlane>> worldPlanes = new List<List<ManualPlane>>();
    private bool[] planesReady = new bool[0];

    // Estado del frame (para debug y pantalla)
    private readonly List<List<DebugTriangle>> debugTriangles = new List<List<DebugTriangle>>();
    private readonly List<Vector3> pointsInside = new List<Vector3>();
    private readonly List<PairState> pairStates = new List<PairState>();
    private bool[] aabbHit = new bool[0];
    private bool[] collided = new bool[0];

    private GUIStyle labelStyle;

    private void Start()
    {
        GeneratePoints();
        CacheMeshes();
    }

    private void Update()
    {
        if (meshes.Count != objs.Count)
            return;

        pointsInside.Clear();
        pairStates.Clear();

        for (int i = 0; i < objs.Count; i++)
        {
            aabbHit[i] = false;
            collided[i] = false;
            planesReady[i] = false;

            // Vértices en mundo y bounding box: se recalculan cada frame,
            // así se adaptan a movimiento, rotación y escala
            UpdateWorldVerticesAndAABB(i);
        }

        // Con debug se arman los planos de todos los modelos para poder dibujarlos
        if (showDebug)
        {
            for (int i = 0; i < objs.Count; i++)
                GetPlanes(i);
        }

        CheckCollisions();
    }

    // ---------- Grilla ----------

    private void GeneratePoints()
    {
        points.Clear();

        size = Vector3Int.Max(size, Vector3Int.one);
        spacing = Mathf.Max(spacing, 0.0001f);

        gridOrigin = transform.position;

        for (int x = 0; x < size.x; x++)
        {
            for (int y = 0; y < size.y; y++)
            {
                for (int z = 0; z < size.z; z++)
                {
                    points.Add(gridOrigin + new Vector3(x, y, z) * spacing);
                }
            }
        }

        gridMin = gridOrigin;
        gridMax = gridOrigin + new Vector3(size.x - 1, size.y - 1, size.z - 1) * spacing;
    }

    // ---------- Mallas, bounding box y planos ----------

    private void CacheMeshes()
    {
        meshes.Clear();
        worldPlanes.Clear();
        debugTriangles.Clear();

        int count = objs.Count;

        worldVertices = new Vector3[count][];
        aabbMin = new Vector3[count];
        aabbMax = new Vector3[count];
        planesReady = new bool[count];
        aabbHit = new bool[count];
        collided = new bool[count];

        for (int i = 0; i < count; i++)
        {
            worldPlanes.Add(new List<ManualPlane>());
            debugTriangles.Add(new List<DebugTriangle>());

            GameObject obj = objs[i];
            MeshFilter meshFilter = obj != null ? obj.GetComponentInChildren<MeshFilter>() : null;

            if (meshFilter == null || meshFilter.sharedMesh == null)
            {
                Debug.LogWarning($"{NameOf(i)} no tiene MeshFilter/Mesh");
                meshes.Add(null);
                continue;
            }

            Mesh mesh = meshFilter.sharedMesh;

            if (!mesh.isReadable)
                Debug.LogWarning($"{NameOf(i)}: activá Read/Write en el import del modelo");

            meshes.Add(new MeshData
            {
                meshTransform = meshFilter.transform,
                vertices = mesh.vertices,
                indices = mesh.triangles,
                center = mesh.bounds.center
            });

            worldVertices[i] = new Vector3[mesh.vertexCount];
        }
    }

    // Bounding box (AABB) a partir de los vértices del modelo ya transformados a mundo
    private void UpdateWorldVerticesAndAABB(int index)
    {
        MeshData data = meshes[index];
        if (data == null)
            return;

        Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);

        for (int k = 0; k < data.vertices.Length; k++)
        {
            Vector3 mundo = data.meshTransform.TransformPoint(data.vertices[k]);

            worldVertices[index][k] = mundo;

            if (mundo.x < min.x) min.x = mundo.x;
            if (mundo.y < min.y) min.y = mundo.y;
            if (mundo.z < min.z) min.z = mundo.z;

            if (mundo.x > max.x) max.x = mundo.x;
            if (mundo.y > max.y) max.y = mundo.y;
            if (mundo.z > max.z) max.z = mundo.z;
        }

        aabbMin[index] = min;
        aabbMax[index] = max;
    }

    // Planos del modelo en mundo; se arman una sola vez por frame
    private List<ManualPlane> GetPlanes(int index)
    {
        if (!planesReady[index])
        {
            worldPlanes[index].Clear();

            List<DebugTriangle> debug = null;

            if (showDebug)
            {
                debug = debugTriangles[index];
                debug.Clear();
            }

            BuildWorldPlanes(index, worldPlanes[index], debug);
            planesReady[index] = true;
        }

        return worldPlanes[index];
    }

    // Un plano por triángulo, normales hacia el centro, sin coplanares
    private void BuildWorldPlanes(int index, List<ManualPlane> planes, List<DebugTriangle> debug)
    {
        MeshData data = meshes[index];
        if (data == null)
            return;

        Vector3[] mundo = worldVertices[index];
        Vector3 centroObjeto = data.meshTransform.TransformPoint(data.center);

        for (int i = 0; i < data.indices.Length; i += 3)
        {
            Vector3 mundoA = mundo[data.indices[i]];
            Vector3 mundoB = mundo[data.indices[i + 1]];
            Vector3 mundoC = mundo[data.indices[i + 2]];

            Vector3 lado1 = mundoB - mundoA;
            Vector3 lado2 = mundoC - mundoA;
            Vector3 cruz = ManualMath.CrossProduct(lado1, lado2);

            // Triángulo degenerado
            if (cruz.sqrMagnitude < 1e-12f)
                continue;

            // 1) Un plano por cada triángulo (tres vértices de la cara)
            Vector3 normal = ManualMath.Normal(cruz);
            ManualPlane plane = new ManualPlane(normal, -ManualMath.DotProduct(normal, mundoA));

            // 3) La normal tiene que mirar hacia el centro del modelo
            bool flipped = false;
            if (plane.GetSignedDistance(centroObjeto) < 0f)
            {
                plane = plane.Flipped();
                flipped = true;
            }

            // 2) Descartar planos coplanares (caras de 4 o 5 vértices quedan con un solo plano)
            bool duplicated = false;
            foreach (ManualPlane existing in planes)
            {
                if (existing.IsCoplanar(plane))
                {
                    duplicated = true;
                    break;
                }
            }

            if (!duplicated)
                planes.Add(plane);

            if (debug != null)
            {
                debug.Add(new DebugTriangle
                {
                    a = mundoA,
                    b = mundoB,
                    c = mundoC,
                    normal = plane.normal,
                    flipped = flipped,
                    discarded = duplicated
                });
            }
        }
    }

    // ---------- Colisiones ----------

    private void CheckCollisions()
    {
        if (onlyControlledObject)
        {
            int controlled = InControl;

            if (controlled < 0 || controlled >= objs.Count)
                return;

            for (int i = 0; i < objs.Count; i++)
            {
                if (i != controlled)
                    CheckPair(controlled, i);
            }
        }
        else
        {
            for (int a = 0; a < objs.Count; a++)
            {
                for (int b = a + 1; b < objs.Count; b++)
                    CheckPair(a, b);
            }
        }
    }

    private void CheckPair(int a, int b)
    {
        if (meshes[a] == null || meshes[b] == null)
            return;

        // Primero las bounding box
        bool aabb = CheckAABB(aabbMin[a], aabbMax[a], aabbMin[b], aabbMax[b]);
        bool collision = false;

        // Solo si las bounding box colisionan se pasa a la verificación con la grilla
        if (aabb)
        {
            aabbHit[a] = true;
            aabbHit[b] = true;

            collision = CheckGridPoints(a, b);

            if (collision)
            {
                collided[a] = true;
                collided[b] = true;
            }
        }

        pairStates.Add(new PairState { a = a, b = b, aabb = aabb, collision = collision });
    }

    private bool CheckAABB(Vector3 minA, Vector3 maxA, Vector3 minB, Vector3 maxB)
    {
        bool colisionX = minA.x <= maxB.x && maxA.x >= minB.x;
        bool colisionY = minA.y <= maxB.y && maxA.y >= minB.y;
        bool colisionZ = minA.z <= maxB.z && maxA.z >= minB.z;

        return colisionX && colisionY && colisionZ;
    }

    // ¿Hay al menos un punto de la grilla dentro de ambos modelos?
    // Solo se recorren los puntos que caen dentro de la intersección de las dos bounding box.
    private bool CheckGridPoints(int a, int b)
    {
        List<ManualPlane> planesA = GetPlanes(a);
        List<ManualPlane> planesB = GetPlanes(b);

        // Sin planos, "estar del lado positivo de todos" sería verdadero para cualquier punto
        if (planesA.Count == 0 || planesB.Count == 0)
            return false;

        Vector3 min = Vector3.Max(aabbMin[a], aabbMin[b]);
        Vector3 max = Vector3.Min(aabbMax[a], aabbMax[b]);

        int x0 = Mathf.Max(0, Mathf.CeilToInt((min.x - gridOrigin.x) / spacing));
        int y0 = Mathf.Max(0, Mathf.CeilToInt((min.y - gridOrigin.y) / spacing));
        int z0 = Mathf.Max(0, Mathf.CeilToInt((min.z - gridOrigin.z) / spacing));

        int x1 = Mathf.Min(size.x - 1, Mathf.FloorToInt((max.x - gridOrigin.x) / spacing));
        int y1 = Mathf.Min(size.y - 1, Mathf.FloorToInt((max.y - gridOrigin.y) / spacing));
        int z1 = Mathf.Min(size.z - 1, Mathf.FloorToInt((max.z - gridOrigin.z) / spacing));

        bool found = false;
        bool collectAll = showDebug && highlightPoints;

        for (int x = x0; x <= x1; x++)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    Vector3 point = points[(x * size.y + y) * size.z + z];

                    if (IsOnPositiveSideOfAll(point, planesA) && IsOnPositiveSideOfAll(point, planesB))
                    {
                        found = true;

                        // Sin debug alcanza con el primero
                        if (!collectAll)
                            return true;

                        pointsInside.Add(point);
                    }
                }
            }
        }

        return found;
    }

    private bool IsOnPositiveSideOfAll(Vector3 point, List<ManualPlane> planes)
    {
        foreach (ManualPlane plane in planes)
        {
            if (plane.GetSignedDistance(point) < 0f)
                return false;
        }

        return true;
    }

    private string NameOf(int index)
    {
        return objs[index] != null ? objs[index].name : $"#{index}";
    }

    // ---------- Notificación en pantalla ----------

    private void OnGUI()
    {
        if (!showOnScreen || !Application.isPlaying || meshes.Count != objs.Count)
            return;

        if (labelStyle == null)
            labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };

        int lines = 1;
        bool anyAABB = false;

        foreach (PairState pair in pairStates)
        {
            if (pair.aabb)
            {
                lines++;
                anyAABB = true;
            }
        }

        if (!anyAABB)
            lines++;

        GUI.Box(new Rect(10, 10, 560, lines * 26 + 14), GUIContent.none);

        float y = 16;

        labelStyle.normal.textColor = Color.white;
        GUI.Label(new Rect(20, y, 540, 26), "Estado de colisiones", labelStyle);
        y += 26;

        if (!anyAABB)
        {
            labelStyle.normal.textColor = Color.green;
            GUI.Label(new Rect(20, y, 540, 26), "Sin colisión", labelStyle);
            return;
        }

        foreach (PairState pair in pairStates)
        {
            if (!pair.aabb)
                continue;

            if (pair.collision)
            {
                labelStyle.normal.textColor = Color.red;
                GUI.Label(new Rect(20, y, 540, 26), $"COLISIÓN: {NameOf(pair.a)} con {NameOf(pair.b)}", labelStyle);
            }
            else
            {
                labelStyle.normal.textColor = Color.yellow;
                GUI.Label(new Rect(20, y, 540, 26), $"Solo AABB (sin colisión real): {NameOf(pair.a)} / {NameOf(pair.b)}", labelStyle);
            }

            y += 26;
        }
    }

    // ---------- Debug visual ----------

    private void OnDrawGizmos()
    {
        Vector3 origin = Application.isPlaying ? gridOrigin : transform.position;

        // Volumen de la grilla y puntos (1 de cada gridDrawStep por eje)
        if (drawGrid)
        {
            Vector3 extent = new Vector3(size.x - 1, size.y - 1, size.z - 1) * spacing;

            Gizmos.color = Color.cyan;
            Gizmos.DrawWireCube(origin + extent * 0.5f, extent);

            Gizmos.color = Color.white;

            int step = Mathf.Max(1, gridDrawStep);

            for (int x = 0; x < size.x; x += step)
            {
                for (int y = 0; y < size.y; y += step)
                {
                    for (int z = 0; z < size.z; z += step)
                        Gizmos.DrawSphere(origin + new Vector3(x, y, z) * spacing, pointSize);
                }
            }
        }

        if (!showDebug || !Application.isPlaying)
            return;

        if (meshes.Count != objs.Count || debugTriangles.Count != objs.Count || aabbHit.Length != objs.Count)
            return;

        // Puntos de la grilla dentro de ambos modelos
        if (highlightPoints)
        {
            Gizmos.color = Color.red;

            foreach (Vector3 point in pointsInside)
                Gizmos.DrawSphere(point, pointSize * 1.5f);
        }

        for (int i = 0; i < objs.Count; i++)
        {
            if (meshes[i] == null)
                continue;

            // Bounding box: verde = libre, amarillo = AABB solapa, rojo = colisión confirmada
            if (drawAABB)
            {
                if (collided[i]) Gizmos.color = Color.red;
                else if (aabbHit[i]) Gizmos.color = Color.yellow;
                else Gizmos.color = Color.green;

                Gizmos.DrawWireCube((aabbMin[i] + aabbMax[i]) * 0.5f, aabbMax[i] - aabbMin[i]);
            }

            // Centro del modelo (hacia donde apuntan las normales)
            if (drawCenters)
            {
                Gizmos.color = Color.yellow;
                Gizmos.DrawSphere(meshes[i].meshTransform.TransformPoint(meshes[i].center), markerSize);
            }

            foreach (DebugTriangle tri in debugTriangles[i])
            {
                if (tri.discarded && !drawDiscarded)
                    continue;

                // Triángulos: verde = aporta un plano, gris = plano descartado por coplanar
                if (drawTriangles)
                {
                    Gizmos.color = tri.discarded ? Color.gray : Color.green;
                    Gizmos.DrawLine(tri.a, tri.b);
                    Gizmos.DrawLine(tri.b, tri.c);
                    Gizmos.DrawLine(tri.c, tri.a);
                }

                // Normales: azul = ya miraba al centro, magenta = se dio vuelta, gris = descartada
                if (drawNormals)
                {
                    if (tri.discarded) Gizmos.color = Color.gray;
                    else if (tri.flipped) Gizmos.color = Color.magenta;
                    else Gizmos.color = Color.blue;

                    Vector3 centroPlano = (tri.a + tri.b + tri.c) / 3f;
                    Gizmos.DrawRay(centroPlano, tri.normal * normalLength);
                }
            }
        }
    }
}

//public class Grid : MonoBehaviour
//{
//    public static class ManualMath
//    {
//        public static Vector3 CrossProduct(Vector3 p1, Vector3 p2)
//        {
//            return new Vector3(p1.y * p2.z - p1.z * p2.y, p1.z * p2.x - p1.x * p2.z, p1.x * p2.y - p1.y * p2.x);
//        }

//        public static float DotProduct(Vector3 p1, Vector3 p2)
//        {
//            return p1.x * p2.x + p1.y * p2.y + p1.z * p2.z;
//        }

//        public static Vector3 Normal(Vector3 p)
//        {
//            float distancia = Mathf.Sqrt(p.x * p.x + p.y * p.y + p.z * p.z);

//            return new Vector3(p.x / distancia, p.y / distancia, p.z / distancia);
//        }
//    }

//    public struct ManualPlane
//    {
//        public Vector3 normal;
//        public float distance; // plano: dot(normal, p) + distance = 0

//        public ManualPlane(Vector3 normal, float distance)
//        {
//            this.normal = normal;
//            this.distance = distance;
//        }

//        public float GetSignedDistance(Vector3 point)
//        {
//            return ManualMath.DotProduct(normal, point) + distance;
//        }

//        public ManualPlane Flipped()
//        {
//            return new ManualPlane(-normal, -distance);
//        }

//        public bool IsCoplanar(ManualPlane other, float epsilon = 0.0001f)
//        {
//            return ManualMath.DotProduct(normal, other.normal) > 1f - epsilon
//                && Mathf.Abs(distance - other.distance) < epsilon;
//        }
//    }

//    private class MeshData
//    {
//        public Vector3[] vertices;
//        public int[] indices;
//        public Vector3 center; // centro en espacio local
//    }

//    [SerializeField] private Vector3Int size = new Vector3Int(10, 10, 10);

//    [SerializeField] private float spacing = 5f;
//    [SerializeField] private float pointSize = 1f;

//    [SerializeField] private List<GameObject> objs = new List<GameObject>();

//    [SerializeField] private bool drawNormals = false;

//    private float maxX, maxY, maxZ;
//    private float minX, minY, minZ;

//    private int InControl => Movement.inControl;

//    public List<Vector3> points = new List<Vector3>();

//    // Datos de malla de cada objeto (mismo índice que objs)
//    private readonly List<MeshData> meshes = new List<MeshData>();

//    private void Start()
//    {
//        GeneratePoints();
//        CacheMeshes();
//    }

//    private void Update()
//    {
//        CheckCollisions();
//    }

//    private void GeneratePoints()
//    {
//        points.Clear();

//        minX = minY = minZ = float.MinValue;
//        maxX = maxY = maxZ = float.MaxValue;

//        for (int x = 0; x < size.x; x++)
//        {
//            for (int y = 0; y < size.y; y++)
//            {
//                for (int z = 0; z < size.z; z++)
//                {
//                    Vector3 position = transform.position + new Vector3(x, y, z) * spacing;

//                    points.Add(position);

//                    if (position.x > maxX) 
//                        maxX = position.x;
//                    if (position.y > maxY) 
//                        maxY = position.y;
//                    if (position.z > maxZ) 
//                        maxZ = position.z;

//                    if (position.x < minX) 
//                        minX = position.x;
//                    if (position.y < minY) 
//                        minY = position.y;
//                    if (position.z < minZ) 
//                        minZ = position.z;
//                }
//            }
//        }
//    }

//    // ---------- Mallas y planos ----------

//    private void CacheMeshes()
//    {
//        meshes.Clear();

//        foreach (GameObject obj in objs)
//        {
//            MeshFilter meshFilter = obj.GetComponent<MeshFilter>();

//            if (meshFilter == null || meshFilter.sharedMesh == null)
//            {
//                Debug.LogWarning($"{obj.name} no tiene MeshFilter/Mesh");
//                meshes.Add(null);
//                continue;
//            }

//            Mesh mesh = meshFilter.sharedMesh;

//            meshes.Add(new MeshData
//            {
//                vertices = mesh.vertices,
//                indices = mesh.triangles,
//                center = mesh.bounds.center
//            });
//        }
//    }

//    // Un plano por triángulo, normales hacia el centro, sin coplanares (en mundo)
//    private List<ManualPlane> BuildWorldPlanes(int index)
//    {
//        List<ManualPlane> planes = new List<ManualPlane>();

//        MeshData data = meshes[index];
//        if (data == null)
//            return planes;

//        Transform t = objs[index].transform;
//        Vector3 centroObjeto = t.TransformPoint(data.center);

//        for (int i = 0; i < data.indices.Length; i += 3)
//        {
//            Vector3 mundoA = t.TransformPoint(data.vertices[data.indices[i]]);
//            Vector3 mundoB = t.TransformPoint(data.vertices[data.indices[i + 1]]);
//            Vector3 mundoC = t.TransformPoint(data.vertices[data.indices[i + 2]]);

//            Vector3 lado1 = mundoB - mundoA;
//            Vector3 lado2 = mundoC - mundoA;
//            Vector3 cruz = ManualMath.CrossProduct(lado1, lado2);

//            // Triángulo degenerado
//            if (cruz.sqrMagnitude < 1e-12f)
//                continue;

//            // 1) Un plano por triángulo
//            Vector3 normal = ManualMath.Normal(cruz);
//            ManualPlane plane = new ManualPlane(normal, -ManualMath.DotProduct(normal, mundoA));

//            // 3) La normal debe mirar al centro del objeto
//            if (plane.GetSignedDistance(centroObjeto) < 0f)
//                plane = plane.Flipped();

//            // 2) Descartar coplanares
//            bool duplicated = false;
//            foreach (ManualPlane existing in planes)
//            {
//                if (existing.IsCoplanar(plane))
//                {
//                    duplicated = true;
//                    break;
//                }
//            }

//            if (duplicated)
//                continue;

//            planes.Add(plane);

//            if (drawNormals)
//            {
//                Vector3 centroPlano = (mundoA + mundoB + mundoC) / 3f;
//                Debug.DrawRay(centroPlano, plane.normal * 2, Color.blue);
//            }
//        }

//        return planes;
//    }

//    // ---------- Colisiones ----------

//    private void CheckCollisions()
//    {
//        int controlled = InControl;

//        if (controlled < 0 || controlled >= objs.Count)
//            return;

//        for (int i = 0; i < objs.Count; i++)
//        {
//            if (i == controlled)
//                continue;

//            if (!isOnGrid(controlled) || !isOnGrid(i))
//                continue;

//            Transform a = objs[controlled].transform;
//            Transform b = objs[i].transform;

//            if (!CheckAABB(a.position, a.localScale, b.position, b.localScale))
//                continue;

//            List<ManualPlane> planesA = BuildWorldPlanes(controlled);
//            List<ManualPlane> planesB = BuildWorldPlanes(i);

//            if (AnyGridPointOnPositiveSide(planesA, planesB))
//                Debug.Log($"{objs[controlled].name} colisiono con {objs[i].name}");
//        }
//    }

//    private bool AnyGridPointOnPositiveSide(List<ManualPlane> planesA, List<ManualPlane> planesB)
//    {
//        foreach (Vector3 point in points)
//        {
//            if (IsOnPositiveSideOfAll(point, planesA) && IsOnPositiveSideOfAll(point, planesB))
//                return true;
//        }

//        return false;
//    }

//    private bool IsOnPositiveSideOfAll(Vector3 point, List<ManualPlane> planes)
//    {
//        foreach (ManualPlane plane in planes)
//        {
//            if (plane.GetSignedDistance(point) < 0f)
//                return false;
//        }

//        return true;
//    }

//    private bool CheckAABB(Vector3 posA, Vector3 sizeA, Vector3 posB, Vector3 sizeB)
//    {
//        Vector3 minA = posA - (sizeA * 0.5f);
//        Vector3 maxA = posA + (sizeA * 0.5f);

//        Vector3 minB = posB - (sizeB * 0.5f);
//        Vector3 maxB = posB + (sizeB * 0.5f);

//        bool colisionX = minA.x <= maxB.x && maxA.x >= minB.x;
//        bool colisionY = minA.y <= maxB.y && maxA.y >= minB.y;
//        bool colisionZ = minA.z <= maxB.z && maxA.z >= minB.z;

//        return colisionX && colisionY && colisionZ;
//    }

//    private bool isOnGrid(int index)
//    {
//        Vector3 p = objs[index].transform.position;

//        return p.x <= maxX && p.x >= minX && p.y <= maxY && p.y >= minY && p.z <= maxZ && p.z >= minZ;
//    }

//    private void OnDrawGizmos()
//    {
//        if (points == null)
//            return;

//        Gizmos.color = Color.white;

//        foreach (Vector3 point in points)
//            Gizmos.DrawSphere(point, pointSize);
//    }

//    //[SerializeField] private Vector3Int size = new Vector3Int(10, 10, 10);

//    //[SerializeField] private float spacing = 5f;
//    //[SerializeField] private float pointSize = 1f;

//    //[SerializeField] private List<GameObject> objs = new List<GameObject>();

//    //private float maxX;
//    //private float maxY;
//    //private float maxZ;

//    //private float minX;
//    //private float minY;
//    //private float minZ;

//    //public int inControl = Movement.inControl;

//    //public List<Vector3> points = new List<Vector3>();

//    //private void Start()
//    //{
//    //    points.Clear();

//    //    GeneratePoints();
//    //}

//    //private void Update()
//    //{
//    //    CheckCollisions();
//    //}

//    //private void GeneratePoints()
//    //{
//    //    points.Clear();

//    //    for (int x = 0; x < size.x; x++)
//    //    {
//    //        for (int y = 0; y < size.y; y++)
//    //        {
//    //            for (int z = 0; z < size.z; z++)
//    //            {
//    //                Vector3 position = transform.position + new Vector3(x, y, z) * spacing;

//    //                points.Add(position);

//    //                if (position.x > maxX)
//    //                    maxX = position.x;

//    //                if (position.y > maxY)
//    //                    maxY = position.y;

//    //                if (position.z > maxZ)
//    //                    maxZ = position.z;

//    //                if (position.x < minX)
//    //                    minX = position.x;

//    //                if (position.y < minY)
//    //                    minY = position.y;

//    //                if (position.z < minZ)
//    //                    minZ = position.z;
//    //            }
//    //        }
//    //    }
//    //}

//    //private void CheckCollisions()
//    //{
//    //    for (int i = 0; i < objs.Capacity; i++)
//    //    {
//    //        if (isOnGrid(inControl) && isOnGrid(i) && i != inControl)
//    //        {
//    //            if (CheckAABB(objs[inControl].transform.position, objs[inControl].transform.position, objs[i].transform.position, objs[i].transform.localScale))
//    //                Debug.Log($"{objs[inControl].name} colisiono con {objs[i].name}");
//    //        }
//    //    }
//    //}

//    //private bool CheckAABB(Vector3 posA, Vector3 sizeA, Vector3 posB, Vector3 sizeB)
//    //{
//    //    Vector3 minA = posA - (sizeA * 0.5f);
//    //    Vector3 maxA = posA + (sizeA * 0.5f);

//    //    Vector3 minB = posB - (sizeB * 0.5f);
//    //    Vector3 maxB = posB + (sizeB * 0.5f);

//    //    bool colisionX = minA.x <= maxB.x && maxA.x >= minB.x;
//    //    bool colisionY = minA.y <= maxB.y && maxA.y >= minB.y;
//    //    bool colisionZ = minA.z <= maxB.z && maxA.z >= minB.z;

//    //    return colisionX && colisionY && colisionZ;
//    //}

//    //private bool isOnGrid(int index)
//    //{
//    //    if (objs[index].transform.position.x < maxX && objs[index].transform.position.x >= minX)
//    //    {
//    //        if (objs[index].transform.position.y < maxY && objs[index].transform.position.y >= minY)
//    //        {
//    //            if (objs[index].transform.position.z < maxZ && objs[index].transform.position.z >= minZ)
//    //            {
//    //                return true;
//    //            }
//    //        }
//    //    }

//    //    return false;
//    //}

//    //private void OnDrawGizmos()
//    //{
//    //    if (points == null)
//    //        return;

//    //    Gizmos.color = Color.white;

//    //    foreach (Vector3 point in points)
//    //    {
//    //        Gizmos.DrawSphere(point, pointSize);
//    //    }
//    //}
//}

