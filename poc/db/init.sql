-- Esquema edge del gateway FCC (SPEC-008 §5): solo tablas, trigger y rol de lectura, sin datos.
-- Lo usan la demo (db/init.sh, que después carga datos-demo.sql) y UAT (db/uat/crear-base.sh).
-- NO tiene secretos escritos: recibe la contraseña del rol como variable de psql.

create schema edge;

create table edge.config_version (
  id      boolean primary key default true check (id),
  version bigint not null
);
insert into edge.config_version values (true, 0);

create table edge.tenant_edge (
  tenant_id  uuid primary key,
  name       text not null,
  plan_code  text not null,
  status     text not null default 'active' check (status in ('active','suspended')),
  updated_at timestamptz not null default now()
);

create table edge.cluster (
  cluster_id   text primary key,
  destinations jsonb not null,             -- {"d1": "http://echo:8080"}
  activity_timeout_ms int not null default 5000,  -- más largo para conexiones persistentes (SignalR)
  updated_at   timestamptz not null default now()
);

create table edge.route (
  route_id      text primary key,
  cluster_id    text not null references edge.cluster,
  match_path    text not null,
  match_methods text[],
  auth_mode     text not null check (auth_mode in ('meta_signature','api_key','jwt','jwt_or_api_key','connection','none')),
  route_family  text not null,
  order_num     int  not null default 0,
  enabled       boolean not null default true,
  updated_at    timestamptz not null default now()
);

create table edge.channel_binding (
  channel     text not null check (channel in ('whatsapp','messenger','instagram')),
  -- account: WABA, página o cuenta de IG. phone_number: phone_number_id de WhatsApp.
  -- WhatsApp se resuelve por número; el WABA solo se usa en eventos que no traen número.
  id_type     text not null default 'account' check (id_type in ('account','phone_number')),
  external_id text not null,
  tenant_id   uuid not null references edge.tenant_edge,
  active      boolean not null default true,
  primary key (channel, id_type, external_id)
);

create table edge.api_key (
  key_hash      text primary key,           -- SHA-256 hex de la clave
  tenant_id     uuid not null references edge.tenant_edge,
  credential_id text not null,
  active        boolean not null default true
);

create table edge.inbound_connection (
  connection_id text primary key,
  tenant_id     uuid not null references edge.tenant_edge,
  strategy      text not null check (strategy in ('api_key','hmac')),
  settings      jsonb not null default '{}',
  secret_refs   text[] not null default '{}',
  key_hashes    text[] not null default '{}',
  active        boolean not null default true,
  updated_at    timestamptz not null default now()
);

create table edge.plan_limit (
  plan_code      text not null,
  route_family   text not null,
  permits        int  not null,
  window_seconds int  not null,
  capture_body   boolean not null default false,
  primary key (plan_code, route_family)
);

create table edge.dev_secret (
  secret_ref text primary key,
  value      text not null
);

-- Cualquier cambio en edge sube la versión y avisa a todas las réplicas (SPEC-008 RF-01).
create function edge.bump_version() returns trigger language plpgsql as $$
declare v bigint;
begin
  update edge.config_version set version = version + 1 returning version into v;
  perform pg_notify('edge_config_changed', v::text);
  return null;
end $$;

do $$
declare t text;
begin
  foreach t in array array['tenant_edge','cluster','route','channel_binding','api_key',
                           'inbound_connection','plan_limit','dev_secret'] loop
    execute format('create trigger %I after insert or update or delete on edge.%I
                    for each statement execute function edge.bump_version()', t || '_bump', t);
  end loop;
end $$;

-- Rol de solo lectura del gateway: acceso transversal SOLO al esquema edge (ADR-021 D5).
-- Primero sin contraseña: si el rol ya existe y falla, PostgreSQL escribe en su registro el SQL completo.
create role fcc_gateway_ro login;
alter role fcc_gateway_ro password :'gateway_db_password';
grant usage on schema edge to fcc_gateway_ro;
grant select on all tables in schema edge to fcc_gateway_ro;
