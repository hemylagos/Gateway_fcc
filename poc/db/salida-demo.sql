-- Datos de ejemplo de la salida, para la demo. Recibe los secretos como variables de psql desde db/init.sh:
--   -v fcc_service_key=... -v erp_sim_key=...
-- Se puede correr más de una vez.
begin;

-- Clave con la que FCC llama a la salida (solo su hash).
insert into edge.service_credential (credential_id, key_hash, scope)
values ('fcc-local', encode(sha256(convert_to(:'fcc_service_key', 'UTF8')), 'hex'), 'salida')
on conflict (credential_id) do update set key_hash = excluded.key_hash, active = true;

-- Clave del ERP. En la demo la recibe el backend echo; con FCC, el simulador de ERP (ver db/locales/fcc-local.sql).
insert into edge.dev_secret values ('dev/erp-sim', :'erp_sim_key')
on conflict (secret_ref) do update set value = excluded.value;

-- Farmacia Demo A: su "ERP" de la demo es el backend echo, dentro de Docker.
-- es_sistema_prueba permite HTTP y la IP privada de Docker, solo para los hosts de allowed_hosts.
insert into edge.outbound_connection
  (tenant_id, conexion, base_url, auth_strategy, auth_settings, secret_ref, allowed_hosts, es_sistema_prueba)
values
  ('11111111-1111-1111-1111-111111111111', 'erp-echo', 'http://echo:8080', 'api_key', '{"header":"X-Api-Key"}',
   'dev/erp-sim', '{echo}', true)
on conflict (tenant_id, conexion) do nothing;

commit;
