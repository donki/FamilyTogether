# Solicitud de acceso a producción en Google Play — Family Together

**Enviada el 2026-12-05 a las 09:45** desde Play Console › Panel (Google dice que suele tardar 7 días o menos y avisa por correo al propietario).
Versión en la prueba cerrada: **2026.11.05.00** (alpha). Verificadores: SwapTest, del 2026-11-16 al 2026-12-02 (12 o más desde el 2026-11-17; hasta 20, 15 al acabar). Pruebas automáticas: 592 de 592 el mismo día.
Vitals en 28 días: ningún bloqueo ni ANR. Sin comentarios en «Comentarios sobre las pruebas». Consola: 16 adquisiciones, 14 dispositivos activos al mes.

Respuestas enviadas, en catalán (el idioma de la consola), tal cual:

## Informació sobre la prova tancada

**Com has reclutat usuaris per a la prova tancada?** (285)

```
Amb una app gratuïta d'intercanvi de proves: desenvolupadors provem les apps dels altres durant 14 dies i cada dia pugem una captura com a prova. No he fet servir cap proveïdor de pagament. També l'he provada en un mòbil real amb Android 16 i en simuladors amb diversos mòbils al grup.
```

**Fins a quin punt t'ha resultat fàcil reclutar verificadors?** — **Difícil** (cal provar cada dia les apps dels companys durant 14 dies).

**Descriu la implicació dels verificadors** (266)

```
Cada dia els verificadors han obert l'app i n'han pujat una captura: la benvinguda, els grups, el mapa i els ajustos. Un usuari real la faria servir amb la família en diversos mòbils alhora (posicions, avisos de zona i SOS), cosa que un verificador sol no pot veure.
```

**Resum dels suggeriments i com els has recollit** (245)

```
No he rebut comentaris escrits. Els he recollit revisant cada dia les captures dels verificadors i la consola de Play, que en 28 dies no mostra cap bloqueig ni ANR. Les millores han sortit de les meves proves amb un grup real de diversos mòbils.
```

## Informació sobre l'aplicació

**A quin públic objectiu va dirigida?** (224)

```
Famílies i grups de confiança que volen saber on són els seus sense donar les dades a tercers: pares i fills, parelles o gent gran. Sense anuncis, sense registre obligatori i amb les ubicacions xifrades d'un mòbil a l'altre.
```

**Com proporciona valor als usuaris?** (243)

```
Mostra al mapa on és cada membre del grup, amb historial, avisos en arribar o sortir de llocs com casa o l'escola i un botó SOS que sona encara que el mòbil estigui en silenci. Les coordenades es xifren al mòbil: el servidor no les pot llegir.
```

**Instal·lacions esperades el primer any** — **0 - 10.000**.

## Preparació per a la producció

**Quins canvis has fet en funció de la prova tancada?** (245)

```
Els verificadors no han informat d'errors, així que no ha calgut cap canvi visible. Durant la prova he reorganitzat el codi d'Android perquè tota l'app quedi coberta per proves automàtiques (90 % del codi); arribarà amb la propera actualització.
```

**Com has decidit que està preparada per a producció?** (257)

```
Les 592 proves automàtiques passen totes, l'he provada en un mòbil real amb Android 16 i amb grups de diversos mòbils, en més de 14 dies de prova la consola no mostra cap bloqueig ni ANR, i la fitxa, la privadesa i la seguretat de les dades estan completes.
```

## Cuando Google lo apruebe

1. Elegir los países en la consola (Producció › Països/Regions › todas › Desa).
2. Pasar la 2026.11.05.00 de alpha a `production` por la API (`edits.tracks.update` + `commit`). Hoy la API responde 400 «Precondition check failed» porque falta el acceso.
