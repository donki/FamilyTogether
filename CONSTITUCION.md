# Constitución — Family Together

> Reglas que solo obligan a **Family Together**. Amplía la constitución común del submódulo
> [`constitution/`](constitution/README.md); solo la contradice donde lo dice expresamente, como
> excepción ([General §10](constitution/CONSTITUCION-GENERAL.md)).
>
> Hasta el 2027-01-01 estas reglas estaban en la constitución común (Mobile §10 y §12, General §1.2 y §1.4, Web §2); el código y los documentos que
> citan «Mobile §10» se refieren a la sección 2 de aquí.
>
> **Última actualización: 2027-01-01**

---

## 1. Por qué tiene servidor, y por qué sin cuenta (excepción a General §1.4)

Su razón de ser es que los miembros de un grupo cerrado vean dónde está cada uno, y eso no existe sin
servidor.

**Excepción — usuario anónimo** *(2026-09-27)*: en lugar de exigir una cuenta de Google o Microsoft, se
entra con un **usuario anónimo de Supabase** creado en el primer arranque, sin pedir nada. Vincularlo a
Google o Microsoft es **opcional** y sirve solo para recuperarlo en otro móvil. Se admite porque cada
persona usa un solo móvil y pedir cuenta a toda la familia (niños, abuelos) frena justo lo que la app
tiene que hacer. Sigue sin haber cuentas ni contraseñas nuestras, y lo demás del principio se cumple
igual.

**Avisos al momento**: el SOS tiene que llegar con la app cerrada, y por eso usa Firebase Cloud
Messaging, solo Messaging ([General §1.2](constitution/CONSTITUCION-GENERAL.md)).

## 2. Usuario anónimo, servidor propio, avisos y ubicación

Reglas registradas el 2026-09-27.

- **Usuario anónimo de Supabase** al primer arranque, sin pedir nada: solo un nombre visible y,
  si quiere, un avatar. **Vincular Google o Microsoft es opcional** y sirve para recuperar el
  usuario en un móvil nuevo. Se verifica el id_token en una Edge Function propia (JWKS del
  proveedor) y al recuperar se pasan los grupos al usuario del móvil nuevo; nunca se fusionan dos
  usuarios, y una cuenta ya vinculada a otro se rechaza con aviso. Lo técnico, en su README.
- **Servidor**: **de momento, un proyecto de supabase.com** (decisión de Josep, 2026-09-27). El
  destino es Supabase autoalojado (Apache 2.0) en Oracle Cloud Always Free, región de la UE,
  distinta de la de Task Manager; pasar de uno a otro es URL y claves, no código. **Sin copia de seguridad diaria fuera de la
  instancia no se pasa a producción.** Solo el 443 abierto; SSH con clave; Studio y la base sin
  acceso público. Sin servidor la app no funciona: su razón de ser es compartir.
- **RLS en todas las tablas**, pertenencia por `EXISTS` sobre los miembros, y las altas (unirse,
  aprobar, expulsar, recuperar) solo por funciones `SECURITY DEFINER` que comprueban el rol. Una
  prueba con un usuario de otro grupo no debe devolver nada.
- **Cifrado (General §5)**: nombre del grupo, nombre visible y avatar de cada miembro, nombre de
  zona **y también las coordenadas** (la base no las necesita: las zonas se detectan en el móvil),
  con la clave del grupo y el prefijo `enc1:`. La clave del grupo **nunca pasa en claro por el
  servidor**: se entrega de móvil a móvil cifrada con ECDH (P-256). En claro solo fechas,
  identificadores, batería y el código de invitación.
- **Una posición se escribe por cada grupo** donde se comparte, cifrada con su clave: así la pausa
  se cumple en origen (lo registrado en pausa en A nunca llega a A) y el historial de cada grupo es
  solo suyo. Retención de **30 días**, borrado por `pg_cron`.
- **FCM, solo Messaging** (sin Analytics ni Crashlytics): mensajes **solo de datos** con el
  identificador del grupo y del evento; el texto visible se monta en el móvil. **Sin temas**: los
  destinatarios los calcula el servidor en el momento del envío. El token es **del móvil**: al
  cambiar de usuario en un móvil se reasigna y se borra del anterior; un `UNREGISTERED` lo borra.
  Cada evento lleva un identificador único y el móvil descarta repetidos. Canales Android separados
  para SOS, zonas y solicitudes.
- **Mapa**: MapLibre GL JS (BSD-3) **empaquetado dentro de la app**, no desde un CDN, con el estilo
  vectorial de OpenFreeMap sin clave. Nada de Google Maps ni Google Play Services para el mapa.
- **Ubicación en segundo plano**: servicio en primer plano de tipo `location` (el de Hiker), umbral
  de 25 m, lecturas con precisión peor de 25 m descartadas, cola local sin conexión que se envía
  con la hora original. Guía para excluirla del ahorro de batería del fabricante.
- **Solo el último móvil que ha entrado comparte ubicación**: al recuperar la cuenta en otro móvil,
  el anterior deja de enviar.
- **Permisos**: ubicación precisa y en segundo plano, servicio en primer plano de tipo location,
  notificaciones y cámara (QR). Todos con declaración en Play Console, vídeo sin cortes y en la ficha.

## 3. Apartado propio en la política de privacidad

*(Josep, 2026-09-29.)* Comparte la ubicación con un grupo, sin cuenta, y pasa por servidor, servicio de
avisos y servicios de mapas: no cabe en los casos genéricos de la política, así que lleva su apartado
con nombre ([Web §2](constitution/CONSTITUCION-WEB.md)): qué se envía y cada cuánto, cómo se cifra, cuánto se
guarda, cómo se borra y qué terceros lo reciben, con nombre.

## 4. Tamaño del DEX: se mide en cada versión

*(Josep, 2026-12-26.)* Está cerca del límite de 10 MB de [Mobile §12](constitution/CONSTITUCION-MOBILE.md)
(19,8 → **9,8 MB** el 2026-12-13) y una biblioteca nueva puede hacerla pasar. En cada versión se suman los
`base/dex/*.dex` del AAB **antes de subirlo**; la cifra se apunta en el CHANGELOG y, si llega a 10 MB,
no se sube hasta bajarla.
