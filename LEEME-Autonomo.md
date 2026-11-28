# Create Industrial · Launcher autónomo

Para Windows de 64 bits. Abre `Create_Industrial_Autonomo.exe`, escribe tu nombre
y pulsa **Jugar**. El primer arranque prepara Java 21, Minecraft 1.21.1, NeoForge
21.1.265 y el modpack. Después arrancas desde el mismo ejecutable. Con 8 GB de RAM total, usa los 3,5 GB propuestos.

- El perfil incluye las recetas y las 120 misiones en español y las texturas Whimscape.
- Un nombre local sirve para un jugador y para servidores que acepten
  identidades locales. Conserva el mismo nombre, incluidas las mayúsculas.
- Si un archivo exacto no está disponible para descarga automática, el
  launcher muestra el enlace del archivo. Descárgalo con su nombre original en
  Descargas, o elige su carpeta con **Buscar archivos**, y vuelve a pulsar
  **Jugar**. El launcher valida el archivo antes de copiarlo.
- En un equipo que ya tenga el modpack, se pueden aprovechar sus archivos
  locales sin abrir la aplicación con la que se instalaron.

El perfil del launcher vive en `%LOCALAPPDATA%\CreateIndustrialLauncher\Perfil-0.4.0`.
Para continuar un mundo previo, copia la carpeta de ese mundo a `saves` del
perfil autónomo. El registro del juego queda en `logs\latest.log` dentro del
perfil. El del instalador de NeoForge queda en `Motor\instalacion-neoforge.log`.

El ZIP contiene el launcher. Java, Minecraft, NeoForge y los archivos del
modpack se obtienen en el primer uso desde fuentes oficiales o desde archivos
locales que coincidan con la versión esperada.

## Descarga de mods

El launcher reutiliza los archivos locales que coincidan con la versión del
modpack. Descarga los mods faltantes desde las fuentes oficiales del catálogo.
Si falla una descarga, el aviso muestra el enlace del archivo pendiente.

## Shader opcional

Whimscape se selecciona en **Paquetes de recursos**. Para usarlo con MakeUp Ultra Fast,
abre **Opciones → Ajustes de vídeo → Paquetes de shaders**, elige **MakeUp Ultra Fast** y
pulsa **Aplicar**. En la configuración del shader puedes elegir un perfil de bajo consumo.
El shader viene desactivado en los perfiles nuevos.

## Actualizaciones automáticas

Al pulsar **Jugar**, el launcher consulta el catálogo firmado en GitHub y aplica los cambios del modpack después de tener todos los archivos requeridos. Las partidas, los
servidores guardados y las opciones personales siguen en su carpeta actual.

El launcher verifica la firma del catálogo antes de usarlo. Cuando falte una descarga autorizada, el aviso de archivos
pendientes indica qué falta para completar la actualización.
