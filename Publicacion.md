# Publicar una actualización de Create Industrial

Windows y macOS consultan updates/actualizacion.json de la rama main de GitHub.

1. Prepara el catálogo, las versiones de CurseForge y las configuraciones de cliente. Usa los CDN oficiales que permitan descarga directa y comprueba el hash de cada archivo.
2. Incrementa la revisión. Ejecuta Publicar-Perfil.ps1 con -CatalogOnly, -PriorManifest y -SigningKeyPath. Usa como entrada el último manifiesto firmado.
3. Verifica la firma con los launchers y publica updates/actualizacion.json. Mantén la clave privada en el equipo de publicación.

Los instaladores se generan en una compilación verificable. Las entregas de Windows tienen un proceso separado de revisión y firma de código.
Desde 0.8.0, incluye el JAR del recetario con -BundledMod y usa -CompressPayload. Los launchers anteriores requieren instalar la nueva compilación una vez para leer el catálogo comprimido. Las versiones nuevas siguen leyendo los catálogos firmados sin comprimir.

El manifiesto de CurseForge incluye Whimscape y MakeUp. El catálogo de los launchers conserva sus entradas equivalentes en texturePacks y shaderPacks.
