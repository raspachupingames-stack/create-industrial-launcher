# Create Industrial Launcher

Launcher de Windows y macOS para Minecraft Java 1.21.1, NeoForge y el perfil Create Industrial. El código del launcher se publica con licencia MIT. Minecraft, NeoForge y los componentes de terceros mantienen sus propias licencias.

## Actualizaciones

El launcher consulta el catálogo de `updates/actualizacion.json` en GitHub. Verifica su firma RSA y comprueba el hash de cada archivo antes de instalarlo. El catálogo contiene versiones, enlaces a las fuentes de los componentes y ajustes del perfil. Los launchers empaquetados se distribuyen por separado.

## Compilación

En Windows, ejecuta `Construir-Launchers.ps1 -Destination <carpeta existente>` con PowerShell 7. El compilador de .NET Framework crea el ejecutable de Windows y el script empaqueta el launcher de macOS. GitHub Actions comprueba la compilación y la sintaxis de JavaScript.

## Code signing policy

La firma del catálogo de actualizaciones verifica que procede de Create Industrial. Para la distribución pública de ejecutables de Windows se usará Authenticode a partir de una compilación verificada de GitHub Actions con aprobación manual. El producto de Windows se identifica como `Create Industrial`. La integración con SignPath requiere la aceptación del proyecto y la configuración de sus responsables de revisión y firma.
