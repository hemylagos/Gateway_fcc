-- SOLO LOCAL: pone FCC (corriendo en esta máquina, puerto 5180) detrás del gateway.
-- /api y /hubs van sin credencial del gateway: FCC valida su propio token. No abrir el túnel con esto cargado.
-- Para quitarlo: delete from edge.route where cluster_id = 'fcc'; delete from edge.cluster where cluster_id = 'fcc';
begin;
insert into edge.cluster (cluster_id, destinations, activity_timeout_ms)
values ('fcc', '{"d1": "http://host.docker.internal:5180"}', 60000)
on conflict (cluster_id) do update set destinations = excluded.destinations, activity_timeout_ms = excluded.activity_timeout_ms;
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values
  ('fcc-webhook', 'fcc', '/webhooks/whatsapp', '{POST}', 'meta_signature', 'meta_webhook'),
  ('fcc-api',     'fcc', '/api/{**rest}',      null,     'none',           'api'),
  ('fcc-hubs',    'fcc', '/hubs/{**rest}',     null,     'none',           'api')
on conflict (route_id) do nothing;
insert into edge.channel_binding (channel, id_type, external_id, tenant_id) values
  ('whatsapp', 'phone_number', 'SIM-50400000000', '11111111-1111-1111-1111-111111111111'),
  ('whatsapp', 'phone_number', 'SIM-50400000001', '22222222-2222-2222-2222-222222222222')
on conflict do nothing;
commit;
