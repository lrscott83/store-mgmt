# Feature — Completar el structured data de "Merchant listings" en catálogos públicos

**Objetivo:** cerrar los 4 avisos no-críticos de Google Merchant listings sobre las páginas de catálogo público: agregar `description`, `brand`, `shippingDetails` y `hasMerchantReturnPolicy` al JSON-LD `Product`/`Offer` que genera `CatalogStaticPageBuilder`.
**Rama:** `test` · **Delivery:** work-unit commit + RDD (`--committed-only`, base = padre del commit) del propio commit.
**Runners:** `dotnet test backend/src/Application.Tests/Application.Tests.csproj --filter CatalogStaticPage` · `dotnet test backend/src/SMCA.sln`.

## Specs

- **S1** — El nodo `Product` publica `description` con `Product.Description` (texto plano, `CatalogStaticPageItem` nuevo campo opcional) cuando no está vacío; si está vacío se omite (no se publica `""`).
- **S2** — El nodo `Product` publica `brand` con el nombre de la tienda (`CatalogStaticPageMeta.SiteName`, que ya es `store.Name`) cuando no está vacío. Forma: `{ "@type": "Brand", "name": <tienda> }`.
- **S3** — Cuando la tienda tiene envío a domicilio activo (`StoreCatalogSettings.DeliveryEnabled == true`), el `Offer` publica `shippingDetails` (`OfferShippingDetails`) con `shippingRate` (`MonetaryAmount`: `DeliveryFee` **en la moneda del producto**, `item.Currency`) y `shippingDestination` (`DefinedRegion`, `addressCountry: "CU"`). Sin envío activo se OMITE (no se inventa). No se emite `deliveryTime`: ese dato no existe (ficha corta antes que inventada).
- **S4** — Todo `Offer` publica `hasMerchantReturnPolicy` (`MerchantReturnPolicy`) fijo: `applicableCountry: "CU"` y `returnPolicyCategory: "https://schema.org/MerchantReturnNotPermitted"`. Es la política real actual (la plataforma no tiene devoluciones).
- **S5** — Aditivo y no-ruptura: los campos nuevos entran como parámetros OPCIONALES al final de `CatalogStaticPageItem`/`CatalogStaticPageMeta`; el contrato de `ICatalogStaticPageWriter` no cambia; el `ItemList` sigue en un único bloque JSON-LD (las aserciones de conteo de bloques se mantienen).
- **S6** — No se toca ningún E2E (no existe E2E que afirme este JSON-LD) ni el frontend Angular.
- **S7** — Serialización con el encoder por defecto de `System.Text.Json` (escapa `<`/`>`): un nombre/descripción con `</script>` no puede cerrar el bloque.

## Tasks

| ID | Qué | S# | Ruta | Estado |
|---|---|---|---|---|
| T1 | Builder: `Description` opcional en `CatalogStaticPageItem`, `Shipping` opcional en `CatalogStaticPageMeta` + record `CatalogStaticPageShipping`; emitir `description`/`brand`/`shippingDetails`/`hasMerchantReturnPolicy` en `ProductJsonLd` enhebrando `SiteName`+`Shipping` desde `Build`→`ItemListJsonLd`→`ProductJsonLd`; tests nuevos (RED→GREEN) | S1,S2,S3,S4,S5,S7 | delegated (worker) | COMPLETADO (ver L4) |
| T2 | Generator: pasar `Description: product.Description` y `Shipping` resuelto de `settings?.DeliveryEnabled`/`DeliveryFee`; tests nuevos | S1,S3 | delegated (worker) | COMPLETADO (ver L4) |
| T3 | Verificación: focused + suite; commit; RDD assess del commit | S5,S6 | parent | COMPLETADO (ver L5) |

## Log

- **L1 (2026-11-26, owner, verbatim — correo de Google):**
  "Merchant listings structured data issues detected in https://pos.playground.sceiba.net/
  Search Console has identified that your site is affected by 4 Merchant listings structured data issue(s)...
  Top non-critical issues: No global identifier provided (e.g., gtin, brand) / Missing field "description" /
  Missing field "shippingDetails" (in "offers") / Missing field "hasMerchantReturnPolicy" (in "offers")"
- **L2 (owner, verbatim):** "y no se puede poner una politica de devolucion fija o que no hay politica de devolucion?" → **Sí**: `MerchantReturnNotPermitted` es el valor oficial schema.org para "no se aceptan devoluciones"; es honesto porque la plataforma no tiene ninguna feature de devoluciones. Decisión del owner: política fija "sin devoluciones".
- **L3 (owner, verbatim):** "dale. Recuerda usar los subagentes ... Usa codegraph ... Ademas tienes que hacer RDD cada vez que toque." → autorización explícita (incluye backend de producción).
- **Evidencia (explorer):** ningún test existente rompe si los campos son opcionales y aditivos (parsean `JsonDocument`, no strings exactos). `GetPublicByStoreIdAsync` → `Task<StoreCatalogSettings?>` (`IStoreCatalogSettingsRepository.cs:36`), entidad completa con `DeliveryEnabled`/`DeliveryFee`. **Cero E2E** afirma el JSON-LD (búsqueda en `SMCA.WebApi.E2ETests/` sin coincidencias). `DeliveryFee` = "moneda del catálogo" (comentario entidad `StoreCatalogSettings.cs:79`); cada `Product.Currency` es la moneda del catálogo → `shippingRate.currency = item.Currency`.
- **L4 (2026-11-26, progreso T1+T2, delegated worker):** implementado test-first. Builder emite `description` (trim, omite si vacío), `brand` (`{@type:Brand,name:SiteName}`), `offers.shippingDetails` (`shippingRate.value=Fee`, `currency=item.Currency`, `shippingDestination.addressCountry=CU`, solo con `Shipping.Enabled`; sin `deliveryTime`) y siempre `offers.hasMerchantReturnPolicy` (`MerchantReturnNotPermitted`/`CU`). Generator enhebra `product.Description` y resuelve `Shipping` desde `settings?.DeliveryEnabled`/`DeliveryFee`. Campos aditivos/opcionales; ItemList en un solo bloque. **Evidencia:** RED 7 fallidos / 100 pasan / 107 → GREEN focused `CatalogStaticPage` **107/107**; suite `Application.Tests` **1953/1953**; spot check del parent re-ejecutado **107/107** (build sin `error MSB`). 14 tests nuevos (10 builder + 4 generator), incluido valor hostil `</script>` en `description`. Diff: 4 files, +297/−19.
- **L5 (2026-11-26, cierre T3 + RDD):** work-unit commit **`9885a495`** (`feat(catalog): complete merchant listings structured data in public catalog pages`; 5 files, +332/−19). RDD del propio commit: `gentle-ai review assess --base-ref 9885a495~1 --committed-only --untracked-scope=exclude --expected-untracked-inventory=sha256:ec2978…` → risk **`medium`** (5 paths, 351 líneas; señal `executable_change` = archivo de tests), `review_due: false` (`under_budget`) ⇒ **ninguna review nativa forzada**. Modo RDD `on` (global). Los untracked pre-existentes `docs/testing/chrome89-compat.*` se excluyeron del candidato (no forman parte del commit).
