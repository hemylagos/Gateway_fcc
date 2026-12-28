-- Rutas de UAT hacia FCC y la clave con la que FCC llama a la salida. Lo corre crear-base.sh, y se puede repetir.
--   -v fcc_url=http://servidor:puerto  -v consola=true|false  -v api=true|false  -v proveedor=true|false  -v fcc_service_key=...   (la clave se guarda solo como hash)
-- Los negocios, sus canales y sus conexiones los carga FCC con el rol fcc_edge_admin (docs/contrato-edge-fcc.md).
-- Los límites por plan esperan la lista de planes (FCC-05): mientras no haya filas en edge.plan_limit, no hay límite por plan.
begin;

-- Dos grupos hacia el mismo FCC: los webhooks esperan 5 s (SPEC-008) y SignalR necesita conexiones largas.
insert into edge.cluster (cluster_id, destinations, activity_timeout_ms) values
  ('fcc-webhooks', jsonb_build_object('d1', :'fcc_url'), 5000),
  ('fcc',          jsonb_build_object('d1', :'fcc_url'), 60000)
on conflict (cluster_id) do update set destinations = excluded.destinations,
  activity_timeout_ms = excluded.activity_timeout_ms, updated_at = now();

insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family, enabled) values
  ('meta-webhook', 'fcc-webhooks', '/webhooks/meta',        '{POST}', 'meta_signature', 'meta_webhook',   true),
  ('fcc-webhook',  'fcc-webhooks', '/webhooks/whatsapp',    '{POST}', 'meta_signature', 'meta_webhook',   true),
  -- Consola de FCC. Van en 'none' porque FCC valida su propio token: el inicio de sesión no lleva token y SignalR lo
  -- manda en la URL. Por eso solo se encienden con RUTAS_CONSOLA=true, y el acceso se cierra a la red interna.
  ('fcc-api',      'fcc',          '/api/{**rest}',         null,     'none',           'api',            :'consola'::boolean),
  ('fcc-hubs',     'fcc',          '/hubs/{**rest}',        null,     'none',           'api',            :'consola'::boolean),
  -- API pública de FCC (CAMBIOS-GATEWAY-15). En 'none' porque FCC valida todo: su token no trae la empresa, /v1/oauth/token
  -- usa Basic y /v1/openapi.json no lleva nada. Authorization llega a FCC sin cambios. Se enciende con RUTAS_API=true.
  ('api-v1',       'fcc',          '/v1/{**rest}',          null,     'none',           'api',            :'api'::boolean),
  -- Avisos de proveedores de WhatsApp (CAMBIOS-GATEWAY-16). En 'none' porque solo FCC conoce el token de cada canal, y con él
  -- comprueba la firma. Una clave con otra forma da 404 sin llegar a FCC. Se enciende con RUTAS_PROVEEDOR=true.
  ('fcc-proveedor', 'fcc-webhooks', '/webhooks/proveedor/{clave:regex(^prov-[0-9a-f]{{32}}$)}', '{GET,POST}', 'none', 'provider_webhook', :'proveedor'::boolean),
  -- Apagada: FCC no atiende /hooks. Se enciende con: update edge.route set enabled = true where route_id = 'client-hooks';
  ('client-hooks', 'fcc-webhooks', '/hooks/{connectionId}', '{POST}', 'connection',     'client_webhook', false)
on conflict (route_id) do update set cluster_id = excluded.cluster_id, match_path = excluded.match_path,
  match_methods = excluded.match_methods, auth_mode = excluded.auth_mode, route_family = excluded.route_family,
  -- /hooks se enciende a mano: volver a correr este archivo no la apaga. Las demás quedan como diga este archivo.
  enabled = case when edge.route.route_id = 'client-hooks' then edge.route.enabled else excluded.enabled end,
  updated_at = now();

insert into edge.service_credential (credential_id, key_hash, scope)
values ('fcc-uat', encode(sha256(convert_to(:'fcc_service_key', 'UTF8')), 'hex'), 'salida')
on conflict (credential_id) do update set key_hash = excluded.key_hash, active = true;

commit;
