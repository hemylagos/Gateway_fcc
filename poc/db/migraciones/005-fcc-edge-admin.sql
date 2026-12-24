-- Rol con el que FCC guarda los negocios, sus números y sus conexiones de salida (CAMBIOS-GATEWAY-10).
-- Se puede correr más de una vez. No tiene secretos: la contraseña llega como variable de psql:
--   -v fcc_edge_admin_password=...   En una base ya creada, ver el README.
begin;

select 'create role fcc_edge_admin login' where not exists (select from pg_roles where rolname = 'fcc_edge_admin') \gexec
alter role fcc_edge_admin password :'fcc_edge_admin_password';
-- Si una llamada falla, PostgreSQL escribe en su registro el SQL completo, y ahí puede ir la clave del negocio.
-- Con esto escribe el error, pero no el SQL. FCC no puede cambiarlo. Aun así, la clave va siempre como parámetro.
-- Solo lo permite un superusuario, y un PostgreSQL administrado (p. ej. el de Azure) no lo da: ahí avisa y sigue.
do $$
begin
  alter role fcc_edge_admin set log_min_error_statement = 'panic';
exception when insufficient_privilege then
  raise warning 'sin superusuario no se pudo ocultar en el registro el SQL que falla de fcc_edge_admin: FCC tiene que mandar la credencial siempre como parámetro';
end $$;
grant usage on schema edge to fcc_edge_admin;

-- FCC suspende y desactiva; no borra negocios ni números.
grant select, insert, update on edge.tenant_edge, edge.channel_binding to fcc_edge_admin;

-- Por columnas: sin secret_ref (lo pone la función) y sin es_sistema_prueba (permite http:// e IP internas).
grant select on edge.outbound_connection to fcc_edge_admin;
grant insert (tenant_id, conexion, base_url, auth_strategy, auth_settings, allowed_hosts, timeout_ms, timeouts_contrato, active, updated_at),
      update (base_url, auth_strategy, auth_settings, allowed_hosts, timeout_ms, timeouts_contrato, active, updated_at)
  on edge.outbound_connection to fcc_edge_admin;

-- El trigger sube config_version con los permisos de su dueño: FCC no escribe esa tabla.
alter function edge.bump_version() security definer set search_path = edge, pg_temp;

-- Si FCC cambia el destino o la forma de autenticarse, la credencial se desconecta y hay que volver a escribirla.
-- Sin esto, quien administre un negocio podría apuntar la conexión a su propio servidor y recibir la clave.
create or replace function edge.soltar_credencial() returns trigger language plpgsql
set search_path = edge, pg_temp as $$
begin
  if session_user = 'fcc_edge_admin'
     and (new.base_url, new.allowed_hosts, new.auth_strategy, new.auth_settings)
         is distinct from (old.base_url, old.allowed_hosts, old.auth_strategy, old.auth_settings) then
    new.secret_ref := null;
    new.es_sistema_prueba := false;   -- un destino nuevo no hereda el permiso de llegar a la red interna
  end if;
  return new;
end $$;
drop trigger if exists outbound_connection_soltar on edge.outbound_connection;
create trigger outbound_connection_soltar before update on edge.outbound_connection
  for each row execute function edge.soltar_credencial();

-- Guarda o reemplaza la credencial. No hay función para leerla.
create or replace function edge.guardar_credencial_salida(p_tenant uuid, p_conexion text, p_valor text) returns void
language plpgsql security definer set search_path = edge, pg_temp as $$
declare ref text := 'fcc/' || p_tenant || '/' || p_conexion;
begin
  if p_valor is null or length(p_valor) not between 1 and 4096 then
    raise exception 'credencial no válida' using errcode = '22023';
  end if;
  perform 1 from edge.outbound_connection where tenant_id = p_tenant and conexion = p_conexion for update;
  if not found then raise exception 'la conexión no existe' using errcode = 'P0002'; end if;
  insert into edge.dev_secret (secret_ref, value) values (ref, p_valor)
    on conflict (secret_ref) do update set value = excluded.value;
  update edge.outbound_connection set secret_ref = ref, updated_at = now()
    where tenant_id = p_tenant and conexion = p_conexion;
end $$;

-- Borra la conexión y su credencial. Solo toca los secretos que guardó FCC (fcc/...).
create or replace function edge.borrar_conexion_salida(p_tenant uuid, p_conexion text) returns boolean
language plpgsql security definer set search_path = edge, pg_temp as $$
declare borrada boolean;
begin
  delete from edge.outbound_connection where tenant_id = p_tenant and conexion = p_conexion;
  borrada := found;
  delete from edge.dev_secret where secret_ref = 'fcc/' || p_tenant || '/' || p_conexion;
  return borrada;
end $$;

revoke all on function edge.guardar_credencial_salida(uuid, text, text), edge.borrar_conexion_salida(uuid, text) from public;
grant execute on function edge.guardar_credencial_salida(uuid, text, text), edge.borrar_conexion_salida(uuid, text) to fcc_edge_admin;

commit;
