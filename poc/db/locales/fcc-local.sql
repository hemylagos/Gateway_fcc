-- SOLO LOCAL: pone FCC (corriendo en esta máquina, puerto 5180) detrás del gateway.
-- /api, /hubs, /v1 y /webhooks/proveedor van sin credencial del gateway: FCC valida la suya. No abrir el túnel con esto cargado.
--
-- Token de FCC en el gateway (CAMBIOS-GATEWAY-9, 3.5). Sirve solo para rutas con auth_mode = 'jwt'; las de abajo
-- van en 'none' y no lo usan. No las pases a 'jwt': el inicio de sesión de FCC no lleva token, el superadmin no
-- lleva empresa_id (daría 401 missing_tenant) y SignalR manda el token en la URL (access_token), no en Authorization.
-- Si una ruta 'jwt' tiene que aceptar el token de FCC, en el .env (no en este archivo):
--   JWT_ISSUER=fcc-api
--   JWT_AUDIENCE=fcc-consola
--   JWT_TENANT_CLAIM=empresa_id
--   JWT_CREDENTIAL_CLAIMS=client_id,sub
--   JWT_DEV_SIGNING_KEY=<Jwt:Clave de los user-secrets de FCC, copiada a mano; 32 bytes o más o el gateway no arranca>
-- y docker compose up -d gateway-a gateway-b. Mientras estén así, demo.ps1 falla en la parte de JWT: quítalas
-- para volver a correrla. Nunca escribas la llave de FCC en el repositorio.
--
-- Firma de Meta (CAMBIOS-GATEWAY-14): META_APP_SECRET del .env tiene que ser igual a WhatsApp:AppSecret de FCC. crear-env.ps1
-- inventa una; si son distintas, el gateway rechaza todos los mensajes con 401 invalid_signature. Cópiala a mano al .env y corre
-- docker compose up -d gateway-a gateway-b. La demo la lee del .env y sigue funcionando. Nunca la escribas en el repositorio.
--
-- Con esto cargado, /webhooks/meta y /v1 van a FCC y demo.ps1 falla, porque espera las respuestas de echo. Antes de la demo:
--   update edge.route set cluster_id = 'ingest' where route_id = 'meta-webhook';
--   update edge.route set cluster_id = 'api', auth_mode = 'jwt_or_api_key' where route_id = 'api-v1';
-- Para volver a FCC, carga este archivo otra vez.
--
-- Para quitarlo todo, en este orden. Sin las dos primeras líneas, la tercera borra también /webhooks/meta y /v1:
--   update edge.route set cluster_id = 'ingest' where route_id = 'meta-webhook';
--   update edge.route set cluster_id = 'api', auth_mode = 'jwt_or_api_key' where route_id = 'api-v1';
--   delete from edge.route where cluster_id = 'fcc';
--   delete from edge.cluster where cluster_id = 'fcc';
--   delete from edge.outbound_connection where conexion = 'erp';
begin;
insert into edge.cluster (cluster_id, destinations, activity_timeout_ms)
values ('fcc', '{"d1": "http://host.docker.internal:5180"}', 60000)
on conflict (cluster_id) do update set destinations = excluded.destinations, activity_timeout_ms = excluded.activity_timeout_ms;
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values
  ('fcc-webhook', 'fcc', '/webhooks/whatsapp', '{POST}', 'meta_signature', 'meta_webhook'),
  ('fcc-api',     'fcc', '/api/{**rest}',      null,     'none',           'api'),
  ('fcc-hubs',    'fcc', '/hubs/{**rest}',     null,     'none',           'api')
on conflict (route_id) do nothing;
-- Messenger, Instagram y WhatsApp por /webhooks/meta: la ruta ya existe (init.sql) y apunta a echo. Si alguien la borró, la repone.
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values
  ('meta-webhook', 'fcc', '/webhooks/meta', '{POST}', 'meta_signature', 'meta_webhook')
on conflict (route_id) do update set cluster_id = excluded.cluster_id;
-- API pública de FCC (CAMBIOS-GATEWAY-15): la ruta ya existe y apunta a echo, con credencial del gateway. Aquí va a FCC, que valida todo.
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values
  ('api-v1', 'fcc', '/v1/{**rest}', null, 'none', 'api')
on conflict (route_id) do update set cluster_id = excluded.cluster_id, auth_mode = excluded.auth_mode;
-- Avisos de proveedores de WhatsApp (CAMBIOS-GATEWAY-16): FCC comprueba la firma. En la demo esta ruta no existe.
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values
  ('fcc-proveedor', 'fcc', '/webhooks/proveedor/{clave:regex(^prov-[0-9a-f]{{32}}$)}', '{GET,POST}', 'none', 'provider_webhook')
on conflict (route_id) do update set cluster_id = excluded.cluster_id, match_path = excluded.match_path;
insert into edge.channel_binding (channel, id_type, external_id, tenant_id) values
  ('whatsapp', 'phone_number', 'SIM-50400000000', '11111111-1111-1111-1111-111111111111'),
  ('whatsapp', 'phone_number', 'SIM-50400000001', '22222222-2222-2222-2222-222222222222')
on conflict do nothing;
-- Salida: la conexión erp de Farmacia Demo hacia el simulador de ERP de FCC (puerto 5182 de esta máquina).
-- La clave es ERP_SIM_KEY del .env (dev/erp-sim): copia ahí el Erp:Clave de los user-secrets del simulador.
insert into edge.outbound_connection
  (tenant_id, conexion, base_url, auth_strategy, auth_settings, secret_ref, allowed_hosts, es_sistema_prueba)
values
  ('11111111-1111-1111-1111-111111111111', 'erp', 'http://host.docker.internal:5182', 'api_key', '{"header":"X-Api-Key"}',
   'dev/erp-sim', '{host.docker.internal}', true)
on conflict (tenant_id, conexion) do update set base_url = excluded.base_url, auth_strategy = excluded.auth_strategy,
  auth_settings = excluded.auth_settings, secret_ref = excluded.secret_ref, allowed_hosts = excluded.allowed_hosts,
  es_sistema_prueba = excluded.es_sistema_prueba, active = true;
commit;
