# Vision-Artificial-Avanzada — Argos

Aplicación de escritorio (C# / .NET 10 / WinForms + OpenCvSharp) para inspeccionar placas ensambladas a partir de una
**golden board** con zonas (ROIs): componentes faltantes, desplazados o invertidos, diferencias contra la golden (objetos
extraños, daños), color, pasta térmica (líneas y puntos) y tornillos. Funciona solo con CPU, pensada para un laptop
y para lotes de miles de imágenes, con una interfaz guiada por pasos para usuarios no técnicos.

## Requisitos y ejecución

- Windows 10/11 y [.NET 10 SDK](https://dotnet.microsoft.com/download).
- Abrir `Argos/Argos.slnx` en Visual Studio y ejecutar el proyecto `Argos`, o desde consola:

```
dotnet run --project Argos/Argos
```

## Proyectos

| Proyecto | Qué contiene |
|---|---|
| `Argos/Argos.Vision` | Núcleo de visión (sin UI): modelos, registro, normalización, inspectores, pipeline por lotes |
| `Argos/Argos` | Interfaz WinForms: asistente de configuración por pasos e inspección |
| `Argos/Argos.SelfTest` | Genera una placa sintética con defectos, valida el pipeline y mide la velocidad |

## Flujo

1. **Receta**: abrir la golden → dibujar ROIs (rectángulo, círculo, elipse, triángulo, polígono) → elegir el tipo:
   - `RegistrationArea`: zona de la placa usada para alinear (excluye el palet y sus reflejos).
   - `PasteLine`: se esqueletiza la pasta golden y se verifica cobertura, huecos, continuidad (nº de tramos) y ancho.
   - `PasteDot`: área de pasta respecto a la golden (mínimo/máximo), relleno y desplazamiento.
   - `Screw`: correlación de bordes con la golden dentro de un margen de búsqueda.
   - `Component`: presencia y desplazamiento de cualquier componente (bordes + intensidad) y, opcionalmente,
     polaridad/orientación (falla si coincide mejor girado 180°: IC, diodo, electrolítico).
   - `Anomaly`: diferencias contra la golden con tolerancia de posición (mín/máx local). Detecta faltantes,
     objetos extraños, daños o puentes sin programar cada caso.
   - `Color`: color medio en CIELAB comparado con la golden (ΔE): LED equivocado, cable, componente cambiado.
   - "Probar con la golden" + "Mostrar lo que se detecta" muestra qué pasta detecta cada zona, para ajustar canal/polaridad/umbral.
2. **Inspección** de cada imagen:
   1. Registro (IR): ORB + RANSAC (rotación + traslación + escala). Si falla, correlación de fase + ECC. Fuera de límites = FAIL.
   2. Análisis de histograma frente a la golden: el histograma decide la corrección (ninguna, ganancia+offset o
      ecualización a la golden), si aplicar flat-field por iluminación no uniforme, y enmascara los reflejos saturados.
   3. Cada ROI se recorta **ya alineada** (solo se interpola el recorte, no la imagen completa) y se inspecciona solo ahí.
   4. PASS si todas las ROIs pasan; si no, FAIL con el motivo.

## Interfaz

Pensada para usuarios no técnicos. Metodología:

- **Asistente por pasos** (staged disclosure; NN/g lo recomienda para novatos y procesos de configuración), al estilo
  de los "Application Steps" de los sistemas de visión comerciales. Panel derecho en modo **Configurar**:
  1. Placa de referencia (golden) → 2. Zona de la placa (alineación) → 3. ¿Qué quieres revisar? →
  4. Probar con la golden → 5. Guardar → 6. Inspeccionar. Cada paso muestra su estado (pendiente / hecho / aviso /
  bloqueado) con icono y texto.
- **Lenguaje sencillo**: "zona" en vez de ROI, tarjetas con icono y descripción, tolerancia
  **Estricta / Normal / Flexible** en lugar de umbrales numéricos.
- **Divulgación progresiva**: los parámetros técnicos quedan en "Opciones avanzadas" (máx. 2 niveles).
- **ISA-101**: base neutra; verde / rojo / ámbar solo para el estado, siempre con texto o icono.
- **Control y libertad** (heurísticas de Nielsen): deshacer/rehacer (Ctrl+Z / Ctrl+Y), Esc cancela el dibujo,
  confirmación antes de perder cambios.
- Modo **Inspeccionar**: veredicto grande (✔ OK / ✖ DEFECTO), contadores, % OK, progreso con tiempo restante,
  detalle por zona e historial filtrable ("solo con defecto").

Línea de comandos: `Argos.exe receta.json [--inspeccion]` abre la receta (con `--inspeccion`, directamente en modo
inspección: acceso directo para operadores).

## Concurrencia (lote)

Productor-consumidor en 3 etapas con `BlockingCollection` acotadas: cargadores (disco + decodificación) → N inspectores
→ un escritor (CSV + imágenes NG). La capacidad acotada mantiene la RAM estable; OpenCV se fija a 1 hilo interno
para paralelizar por imagen sin sobre-suscripción. La UI recibe los resultados por una `ConcurrentQueue`.

Patrones: Strategy (inspectores, registradores), Factory (`InspectorFactory`), Template Method (`RoiInspectorBase`),
Chain of Responsibility (`RegistrationChain`), Producer-Consumer (`BatchProcessor`), modelo golden inmutable compartido.

## Prueba sintética

```
dotnet run --project Argos/Argos.SelfTest -- <carpeta_salida> 200
```
