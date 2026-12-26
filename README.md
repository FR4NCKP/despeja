# Despeja

Libera espacio en tu PC con Windows. Analiza el disco que elijas, te muestra qué es basura y qué quizá ya no necesites, y lo borras con un clic en el icono de basura.

Nada se borra hasta que tú lo pulsas. Sin cuentas, sin anuncios y sin conexión a internet.

**[Descargar Despeja.exe](https://github.com/FR4NCKP/despeja/releases/latest/download/Despeja.exe)** (98 KB, Windows 10 y 11 de 64 bits) · [Página de Despeja](https://franck-hub.pages.dev/despeja/)

## Usar

1. Descarga `Despeja.exe` y ábrelo. No se instala.
2. Si Windows muestra "Windows protegió su PC", pulsa **Más información > Ejecutar de todas formas**. Aparece porque el programa no tiene una firma digital de pago.
3. Elige el disco arriba y espera a que diga "Análisis listo".
4. Pulsa el icono de carpeta para ver qué hay dentro, o el de basura para eliminarlo.
5. En **Qué ocupa espacio** puedes entrar carpeta por carpeta y ver cuánto pesa cada una.

## Qué encuentra

| Sección | Qué incluye | Qué pasa al borrar |
|---|---|---|
| Basura segura | Temporales de más de 2 días, cachés de navegadores y apps, informes de errores, descargas de Windows Update | Se borra para siempre. Windows y tus programas la vuelven a crear si la necesitan |
| Tal vez ya no lo necesites | Papelera, proyectos de Clipchamp, modelos de IA, emulador de Android, descargas de Gradle, Maven y NuGet | Se borra para siempre. Si no se puede volver a descargar, pregunta otra vez |
| Descargas olvidadas | Archivos y carpetas de más de 20 MB con más de un mes en Descargas | Van a la Papelera |
| Restos de programas | Carpetas de más de 50 MB en AppData, sin cambios en 2 meses, cuyo programa no aparece instalado | Pregunta y van a la Papelera |
| Archivos grandes y antiguos | Videos, comprimidos e imágenes de disco de más de 100 MB sin cambios en 3 meses | Van a la Papelera |
| Programas que más ocupan | Los de más de 300 MB instalados en ese disco | Abre la configuración de Windows para desinstalarlos |

## Cómo cuida tus archivos

- No sigue enlaces a otras carpetas: si una caché apunta a tus documentos, no los toca.
- Se niega a borrar carpetas completas como el disco, Windows, tu usuario o Documentos.
- En **Qué ocupa espacio** no deja borrar carpetas de Windows, de programas instalados, de otros usuarios ni las principales del tuyo, y explica por qué. Lo demás pregunta antes y va a la Papelera.
- Avisa cuando algo está en OneDrive, porque también se borraría de la nube.
- Si un programa está abierto, te pide cerrarlo antes de borrar su caché. Los archivos en uso se quedan.
- De los navegadores solo borra copias de páginas: no toca contraseñas, sesiones ni historial.
- Solo pide permiso de administrador para tres elementos de Windows, con rutas fijas escritas en el código.

### Límites

- Lo que se borra de las dos primeras secciones no se puede recuperar.
- Lo que va a la Papelera sigue ocupando espacio hasta que la vacías.
- "Archivos grandes y antiguos" puede mostrar archivos personales: revísalos antes.
- "Restos de programas" compara nombres, así que puede equivocarse: revisa la carpeta antes de borrarla.
- El tamaño de la carpeta Windows sale algo mayor que el real, porque Windows reutiliza archivos.
- No analiza memorias USB ni unidades de red.

## Cómo está hecho

C# y WPF sobre .NET Framework 4.8, que ya viene con Windows. Sin dependencias.

| Qué | Dónde |
|---|---|
| Qué se considera basura | [`Catalog.cs`](src/Catalog.cs) |
| Cómo se mide y se borra | [`Cleaner.cs`](src/Cleaner.cs) |
| Qué carpetas protege, cuánto ocupan y qué son restos | [`Folders.cs`](src/Folders.cs) |
| Ventana y acciones | [`Ui.cs`](src/Ui.cs) y [`window.xaml`](src/window.xaml) |

### Compilarlo

Usa el compilador incluido en Windows, así que no hay que instalar nada:

```powershell
powershell -ExecutionPolicy Bypass -File src\compilar.ps1
```

Crea `Despeja.exe` en la carpeta principal.

## Licencia

MIT con Commons Clause: puedes usarlo, modificarlo y compartirlo, pero no venderlo. Ver [LICENSE](LICENSE).
