# Family Together

Localización familiar para Android: los miembros de un grupo cerrado (familia, amigos) ven la
última posición y los recorridos de los demás, reciben avisos al entrar o salir de zonas y pueden
mandar un SOS. Sin cuentas: el usuario es anónimo y puede vincular Google o Microsoft para
recuperarlo en otro móvil. En castellano e inglés.


## Dónde conseguirla

- **Google Play:** https://play.google.com/store/apps/details?id=com.socratic.familytogether (de
  momento en prueba cerrada: solo la ven los testers).
- **Releases de GitHub** (el APK de cada versión): https://github.com/donki/FamilyTogether/releases.
  Se instala a mano en el móvil (Android 7 o posterior) permitiendo instalar aplicaciones de origen
  desconocido.

## Cómo está hecha

- `FamilyTogether.Core` — cliente de Supabase por HTTP (sin SDK), cifrado de extremo a extremo
  (AES-256-GCM con la clave del grupo, ECDH P-256 para entregarla de móvil a móvil), modelos, cola
  local de posiciones (SQLite), detección de zonas y SOS.
- `FamilyTogether.Mobile` — app .NET MAUI para Android: mapa (MapLibre GL empaquetado + OpenFreeMap),
  servicio de ubicación en primer plano, avisos por Firebase Cloud Messaging (solo Messaging).
- `supabase/` — esquema, RLS, funciones, `pg_cron` y Edge Functions (avisos, vincular y recuperar).
- Contrato técnico: [docs/ARQUITECTURA.md](docs/ARQUITECTURA.md). Especificación:
  [docs/ESPECIFICACION.md](docs/ESPECIFICACION.md). Reglas: `constitution/` (Mobile §10).

## Privacidad

Lo que se escribe (nombres, zonas) **y las coordenadas** viajan cifrados con una clave que solo
tienen los móviles del grupo: el servidor guarda datos que no puede leer. Detalle en
[PRIVACY.md](PRIVACY.md).

## Compilar

Configuración local (servidor, Firebase, OAuth) en `familytogether.local.props` (no se versiona; hay un
ejemplo en `familytogether.local.props.example`). Sin ella la app compila y avisa de que no hay servidor.

```powershell
dotnet build FamilyTogether.Mobile\FamilyTogether.Mobile.csproj -c Release -f net10.0-android36.0
dotnet test FamilyTogether.Core.Tests
```

## Pruebas

592 pruebas (xUnit), todas pasan; el banco tarda unos 30 s (sin contar la compilación). Medido el
2026-11-27 con el script común `Mobile/Shared/cobertura-app.py` (constitución General §8.6):

- **Cobertura sobre toda la app: 90,1 %** (8334 de 9248 líneas ejecutables de C# de Core y Mobile).

Cómo se consigue: `FamilyTogether.Core.Tests\App\FamilyTogether.App.csproj` compila **toda la app
MAUI** (páginas, controles, servicios y la lógica de la parte nativa) para `net10.0`, sin Android,
y las pruebas crean las páginas con su constructor y las manejan sin pantalla (`Ui\`: pulsan
botones, contestan los diálogos, disparan los temporizadores) con dobles de MAUI (preferencias,
almacén seguro, hilo principal, animaciones, WebView del mapa) y un servidor Supabase falso con
estado (`World`). Lo que hacía el servicio de ubicación, el FCM, los avisos y el inicio automático
está en `Services\Native\` (sin tipos de Android); en `Platforms\Android` solo queda la llamada al
sistema, que no se ejecuta aquí y **cuenta como no cubierta** (unas 720 líneas: es casi todo lo que
falta).

**Cómo se cuenta «toda la app»** (`Mobile/Shared/cobertura-app.py`, el script común de General §8.6):
solo código ejecutable. En lo que compila el banco, las líneas que marca coverlet (sin excluir
`CompilerGeneratedAttribute`: los métodos `async` y las lambdas cuentan); lo que no compila
(`Platforms\Android`, los `#if ANDROID`) se estima con las mismas reglas (sentencias, cuerpos de
métodos y accesores; fuera interfaces, enums, declaraciones, `using`, atributos y comentarios) y
cuenta como **no cubierto**. `tools\cobertura-app.py` es el recuento viejo (da más).

El servidor es falso (`FakeSupabase`): ninguna prueba sale a la red. Las de integración contra el
Supabase real solo corren con `FT_INTEGRATION=1`.

```powershell
dotnet test FamilyTogether.Core.Tests
# con cobertura
dotnet test FamilyTogether.Core.Tests --collect:"XPlat Code Coverage" --results-directory cov
# un --report por cada coverage.cobertura.xml de cov\ (son dos), cada uno con --defines= vacío
python ..\Shared\cobertura-app.py --app . --report=cov\<id1>\coverage.cobertura.xml --defines= --report=cov\<id2>\coverage.cobertura.xml --defines= --detalle
```

## Licencia

MIT. Dependencias y sus licencias en [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
