-- Si el sistema del negocio reconoce Idempotency-Key (CAMBIOS-GATEWAY-13). Se puede correr más de una vez.
-- En una base ya creada va ANTES de levantar la versión nueva: la salida lee esta columna. Ver el README.
begin;

-- false: un POST, PUT, PATCH o DELETE solo se repite si no se pudo abrir la conexión. Con true, también si el sistema
-- no contestó, porque descarta el repetido.
alter table edge.outbound_connection add column if not exists reconoce_idempotencia boolean not null default false;

grant insert (reconoce_idempotencia), update (reconoce_idempotencia) on edge.outbound_connection to fcc_edge_admin;

-- Un destino nuevo no hereda el dato: quizá no reconoce la clave y crearía dos pedidos.
-- Va aparte de edge.soltar_credencial para que volver a correr la 005 no lo quite.
create or replace function edge.soltar_idempotencia() returns trigger language plpgsql
set search_path = edge, pg_temp as $$
begin
  if session_user = 'fcc_edge_admin' and new.base_url is distinct from old.base_url then
    new.reconoce_idempotencia := false;
  end if;
  return new;
end $$;
drop trigger if exists outbound_connection_idempotencia on edge.outbound_connection;
create trigger outbound_connection_idempotencia before update on edge.outbound_connection
  for each row execute function edge.soltar_idempotencia();

commit;
