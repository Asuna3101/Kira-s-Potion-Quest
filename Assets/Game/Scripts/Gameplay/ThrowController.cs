using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Chocoflan.KiraPotionQuest
{
    /// <summary>
    /// Mecanica "Lanzar" del GDD, marcada ahi como **por alcance** (opcional):
    /// "usar el mouse para apuntar y soltar el ingrediente", con proyeccion de trayectoria.
    ///
    /// Como se usa: click izquierdo SOBRE el ingrediente y arrastrar hacia atras
    /// (estilo Angry Birds). Mientras se arrastra aparecen puntos con la trayectoria
    /// prevista. Al soltar, el ingrediente sale disparado.
    ///
    /// Se puede desactivar por completo desde GameManager.enableThrow sin romper nada:
    /// la mecanica principal (Levitar) es independiente de este script.
    /// </summary>
    [RequireComponent(typeof(LevitationController))]
    public class ThrowController : MonoBehaviour
    {
        [Header("Lanzar")]
        [Tooltip("Arrastre minimo (en unidades) para que cuente como lanzamiento y no como simple click.")]
        public float minDrag = 0.35f;

        [Tooltip("Arrastre maximo considerado; mas alla no gana potencia. El mockup de arte marca 1.8 u.")]
        public float maxDrag = 1.8f;

        [Tooltip("Impulso por unidad de arrastre.")]
        public float powerPerUnit = 4.2f;

        [Tooltip("Multiplica lo que se arrastra. Con 1 hay que recorrer los 1.8 u " +
                 "enteros para el tiro mas fuerte; con 2.5 basta con 0.72 u.\n\n" +
                 "Hace falta porque en PANTALLA COMPLETA el ingrediente queda pegado " +
                 "al borde de abajo y no hay sitio fisico donde arrastrar: para " +
                 "lanzar hacia arriba se tira hacia abajo, y el escritorio ya no esta " +
                 "ahi para seguir. Subelo si el tiro se queda corto.")]
        [Range(1f, 5f)]
        public float sensibilidadArrastre = 2.5f;

        [Header("Mana")]
        [Tooltip("Mana que gasta un lanzamiento a MAXIMA potencia.")]
        public float manaLanzarMax = 18f;

        [Tooltip("Mana que gasta el lanzamiento mas flojo. Entre uno y otro se " +
                 "reparte segun lo que se haya estirado.")]
        public float manaLanzarMin = 6f;

        [Header("Proyeccion de trayectoria")]
        public int previewDots = 14;
        public float previewStep = 0.08f;

        [Tooltip("Diametro de cada punto de la trayectoria. El mockup de arte marca 0.15 u.")]
        public float previewDotSize = 0.15f;

        LevitationController m_Levitation;
        Camera m_Camera;
        readonly List<Transform> m_Dots = new List<Transform>();

        Ingredient m_Aiming;
        Vector2 m_AimStartWorld;

        // Puntero VIRTUAL para apuntar. No es la posicion real del mouse: cuando
        // el cursor llega al borde de la pantalla, el sistema deja de moverlo y la
        // posicion se queda pegada al borde. Si se apuntara con esa posicion, el
        // estiramiento se congelaba e incluso cambiaba de direccion al resbalar
        // por el borde. Aqui se sigue sumando el MOVIMIENTO del mouse, que si
        // llega aunque el cursor ya no pueda avanzar, asi que el tiro se puede
        // seguir cargando fuera de la pantalla.
        Vector2 m_PunteroVirtual;
        Transform m_DotsRoot;

        bool Enabled => GameManager.Instance == null || GameManager.Instance.enableThrow;

        /// <summary>
        /// Ultimo ingrediente lanzado y cuantos lanzamientos van. Solo lectura: lo usa la
        /// varita de Kira (WandFollower) para seguir al ingrediente mientras vuela.
        /// </summary>
        public Ingredient LastThrown { get; private set; }
        public int ThrowCount { get; private set; }

        void Awake()
        {
            m_Levitation = GetComponent<LevitationController>();
            m_Camera = m_Levitation.worldCamera != null ? m_Levitation.worldCamera : Camera.main;
            BuildDots();
        }

        void BuildDots()
        {
            var root = new GameObject("TrajectoryPreview");
            root.transform.SetParent(transform, false);
            m_DotsRoot = root.transform;

            Material mat = PlaceholderArt.UnlitSpriteMaterial();
            for (int i = 0; i < previewDots; i++)
            {
                var dot = new GameObject("AimDot_" + i);
                dot.transform.SetParent(m_DotsRoot, false);
                var sr = dot.AddComponent<SpriteRenderer>();
                sr.sprite = PlaceholderLibrary.Get(ArtKind.AimDot, 1, 1);
                sr.sortingLayerName = "FX";
                sr.sortingOrder = 10;

                // El sprite placeholder mide 1 tile (0.5 u); el documento de arte
                // pide puntos de 0.15 u de diametro.
                float native = sr.sprite.bounds.size.x;
                if (native > 0.0001f)
                {
                    float k = previewDotSize / native;
                    dot.transform.localScale = new Vector3(k, k, 1f);
                }
                float a = 1f - (float)i / previewDots;
                sr.color = new Color(1f, 1f, 1f, 0.25f + 0.6f * a);
                if (mat != null) sr.sharedMaterial = mat;
                dot.SetActive(false);
                m_Dots.Add(dot.transform);
            }
        }

        void Update()
        {
            if (!Enabled) { HideDots(); return; }

            var gm = GameManager.Instance;
            if (KiraIntro.EnCurso || (gm != null && gm.State != LevelState.Playing)) { CancelAim(); return; }

            var mouse = Mouse.current;
            if (mouse == null || m_Camera == null) return;

            Vector2 pantallaReal = mouse.position.ReadValue();
            Vector2 world = m_Levitation.ScreenToWorld(pantallaReal);

            // Levitar tiene prioridad: no se apunta mientras se esta levitando.
            if (m_Levitation.IsLevitating) { CancelAim(); return; }

            if (mouse.leftButton.wasPressedThisFrame)
            {
                Ingredient sel = m_Levitation.Selected;
                if (sel != null && !sel.IsBroken && !sel.IsDelivered &&
                    ((Vector2)sel.transform.position - world).magnitude <= 0.6f)
                {
                    m_Aiming = sel;
                    m_AimStartWorld = sel.transform.position;
                    m_PunteroVirtual = pantallaReal;
                }
            }

            if (m_Aiming == null)
            {
                m_PunteroVirtual = pantallaReal;
                return;
            }

            if (m_Aiming.IsBroken || m_Aiming.IsDelivered) { CancelAim(); return; }

            ActualizarPunteroVirtual(mouse, pantallaReal);
            Vector2 worldApuntado = m_Levitation.ScreenToWorld(m_PunteroVirtual);

            // Apuntar: se arrastra HACIA ATRAS, el ingrediente sale en sentido opuesto.
            Vector2 pull = m_AimStartWorld - worldApuntado;

            // Lo que se arrastra DE VERDAD, para decidir si fue un lanzamiento o
            // un simple click. Esto no se multiplica: si no, el minimo se volveria
            // tan pequeno que cualquier temblor del mouse lanzaria el ingrediente.
            float arrastreReal = pull.magnitude;

            // La fuerza si se multiplica, para no depender de cuanto sitio quede
            // en pantalla hacia ese lado.
            float len = Mathf.Min(arrastreReal * sensibilidadArrastre, maxDrag);

            Vector2 launchVelocity = pull.sqrMagnitude < 0.000001f
                ? Vector2.zero
                : pull.normalized * len * powerPerUnit;

            if (mouse.leftButton.isPressed)
            {
                if (arrastreReal >= minDrag) DrawTrajectory(m_Aiming, launchVelocity);
                else HideDots();
            }
            else
            {
                HideDots();
                if (arrastreReal >= minDrag)
                {
                    // Cuesta mana, y cuanto mas fuerte el tiro mas cuesta.
                    float fuerza = maxDrag > 0.0001f ? Mathf.Clamp01(len / maxDrag) : 1f;
                    float coste = Mathf.Lerp(manaLanzarMin, manaLanzarMax, fuerza);

                    if (gm != null && !gm.GastarDeGolpe(coste))
                    {
                        gm.ShowHint("No queda maná para lanzar.");
                        m_Aiming = null;
                        return;
                    }

                    Rigidbody2D rb = m_Aiming.Body;
                    if (rb != null)
                    {
                        m_Aiming.EndLevitate();
                        rb.linearVelocity = launchVelocity;
                        LastThrown = m_Aiming;
                        ThrowCount++;
                        AudioDirector.Reproducir(Sonido.Lanzar);
                    }
                }
                m_Aiming = null;
            }
        }

        /// <summary>
        /// Mueve el puntero virtual con el que se apunta.
        ///
        /// Mientras el cursor va por dentro de la pantalla se usa su posicion tal
        /// cual, para que el estiramiento siga al mouse exactamente. En cuanto
        /// toca un borde se pasa a sumar el MOVIMIENTO (delta): el sistema sigue
        /// informando de cuanto se mueve el mouse aunque el cursor ya no pueda
        /// avanzar, asi que el tiro se puede seguir cargando sin soltar.
        ///
        /// El puntero virtual se limita a una pantalla de margen por lado: mas
        /// alla no sirve de nada, porque la fuerza ya esta tope por maxDrag, y
        /// evita que se escape a valores enormes si alguien arrastra sin parar.
        /// </summary>
        void ActualizarPunteroVirtual(Mouse mouse, Vector2 pantallaReal)
        {
            const float margen = 2f;   // px: a esta distancia del borde ya esta pegado

            bool dentro = pantallaReal.x > margen && pantallaReal.x < Screen.width - margen &&
                          pantallaReal.y > margen && pantallaReal.y < Screen.height - margen;

            if (dentro)
            {
                m_PunteroVirtual = pantallaReal;
                return;
            }

            m_PunteroVirtual += mouse.delta.ReadValue();
            m_PunteroVirtual = new Vector2(
                Mathf.Clamp(m_PunteroVirtual.x, -Screen.width, Screen.width * 2f),
                Mathf.Clamp(m_PunteroVirtual.y, -Screen.height, Screen.height * 2f));
        }

        void DrawTrajectory(Ingredient ing, Vector2 v0)
        {
            Vector2 p0 = ing.transform.position;
            Vector2 g = Physics2D.gravity * ing.normalGravityScale;

            for (int i = 0; i < m_Dots.Count; i++)
            {
                float t = (i + 1) * previewStep;
                Vector2 p = p0 + v0 * t + 0.5f * g * t * t;
                m_Dots[i].position = new Vector3(p.x, p.y, 0f);
                m_Dots[i].gameObject.SetActive(true);
            }
        }

        void HideDots()
        {
            for (int i = 0; i < m_Dots.Count; i++)
                if (m_Dots[i].gameObject.activeSelf) m_Dots[i].gameObject.SetActive(false);
        }

        void CancelAim()
        {
            m_Aiming = null;
            HideDots();
        }
    }
}
