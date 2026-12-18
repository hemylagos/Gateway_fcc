-- Registro de tráfico en PostgreSQL (SPEC-008 RF-07 y 5.3). Se puede correr más de una vez.
-- Recibe la clave del rol como variable de psql: -v traffic_db_password=...
begin;

create table if not exists edge.traffic_log (
  id            uuid        not null,
  ts            timestamptz not null,
  replica       text,
  tenant_id     uuid,                          -- null si no se pudo resolver
  tenant_marker text,                          -- 'multi' | 'orphan' | null
  direction     text        not null default 'in',
  route_id      text,
  credential_id text,
  method        text,
  path          text,                          -- sin la parte de consulta (?...)
  status_code   int,
  latency_ms    int,
  req_bytes     bigint,
  limit_state   text,                          -- 'ok' | 'over' | 'rejected'
  trace_id      text not null,
  error_code    text,
  primary key (ts, id)
) partition by range (ts);

create index if not exists traffic_log_tenant_ts on edge.traffic_log (tenant_id, ts desc);
create index if not exists traffic_log_trace on edge.traffic_log (trace_id);

-- Crea las particiones de ayer a dentro de 3 días y borra las más viejas que p_dias.
create or replace function edge.traffic_log_mantener(p_dias int default 7) returns void
language plpgsql security definer set search_path = pg_catalog as $$
declare
  hoy date := (now() at time zone 'UTC')::date;
  d date;
  r record;
begin
  if p_dias < 1 then raise exception 'p_dias debe ser 1 o más'; end if;
  perform pg_advisory_xact_lock(hashtext('edge.traffic_log'));   -- las réplicas no chocan
  for d in select hoy + i from generate_series(-1, 3) i loop
    execute format('create table if not exists edge.%I partition of edge.traffic_log for values from (%L) to (%L)',
      'traffic_log_' || to_char(d, 'YYYYMMDD'), d::text || ' 00:00:00+00', (d + 1)::text || ' 00:00:00+00');
  end loop;
  for r in select c.relname from pg_inherits i join pg_class c on c.oid = i.inhrelid
            where i.inhparent = 'edge.traffic_log'::regclass
              and c.relname < 'traffic_log_' || to_char(hoy - p_dias, 'YYYYMMDD') loop
    execute format('drop table edge.%I', r.relname);
  end loop;
end $$;
revoke all on function edge.traffic_log_mantener(int) from public;

-- Rol propio: solo puede agregar registros, no leerlos ni cambiar la configuración.
select 'create role fcc_gateway_log login' where not exists (select from pg_roles where rolname = 'fcc_gateway_log') \gexec
alter role fcc_gateway_log password :'traffic_db_password';
grant usage on schema edge to fcc_gateway_log;
grant insert on edge.traffic_log to fcc_gateway_log;
grant execute on function edge.traffic_log_mantener(int) to fcc_gateway_log;

select edge.traffic_log_mantener();
commit;
