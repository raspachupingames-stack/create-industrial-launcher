# Publicar una actualización de Create Industrial

Windows y macOS consultan updates/actualizacion.json de la rama main de GitHub.

1. Prepara el catálogo, las versiones de CurseForge y las configuraciones de cliente. Usa los CDN oficiales que permitan descarga directa y comprueba el hash de cada archivo.
2. Incrementa la revisión. Ejecuta Publicar-Perfil.ps1 con -CatalogOnly, -PriorManifest y -SigningKeyPath. Usa como entrada el último manifiesto firmado.
3. Verifica la firma con los launchers y publica updates/actualizacion.json. Mantén la clave privada en el equipo de publicación.

Los instaladores se generan en una compilación verificable. Las entregas de Windows tienen un proceso separado de revisión y firma de código.
