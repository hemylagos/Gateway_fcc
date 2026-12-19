-- Salida hacia el ERP de cada negocio (ADR-021 D6, CAMBIOS-GATEWAY-6). Se puede correr más de una vez.
-- No tiene secretos: las claves de servicio se guardan como hash y los secretos del ERP en edge.dev_secret.
begin;

-- Conexión de un negocio hacia su sistema (ERP). FCC la nombra en /salida/{conexion}/...
create table if not exists edge.outbound_connection (
  tenant_id          uuid    not null references edge.tenant_edge(tenant_id),
  conexion           text    not null check (conexion ~ '^[a-z0-9-]{1,40}$'),
  base_url           text    not null,
  auth_strategy      text    not null check (auth_strategy in ('api_key','bearer','basic','none')),
  auth_settings      jsonb   not null default '{}',      -- p. ej. {"header":"X-Api-Key"}; nunca el secreto
  secret_ref         text,                               -- nombre en edge.dev_secret (en AWS, Secrets Manager)
  allowed_hosts      text[]  not null,
  timeout_ms         int     not null default 5000 check (timeout_ms between 100 and 30000),
  timeouts_contrato  jsonb   not null default '{}',      -- tiempo propio por contrato, p. ej. {"productos": 8000}
  es_sistema_prueba  boolean not null default false,
  active             boolean not null default true,
  updated_at         timestamptz not null default now(),
  primary key (tenant_id, conexion)
);

-- Claves con las que FCC se identifica ante la salida. Se guardan como SHA-256 hex, igual que las API keys.
create table if not exists edge.service_credential (
  credential_id text primary key,
  key_hash      text not null unique,
  scope         text not null check (scope in ('salida')),
  active        boolean not null default true
);

-- Recarga sin reinicio: mismo trigger de versión que las demás tablas de edge.
drop trigger if exists outbound_connection_bump on edge.outbound_connection;
create trigger outbound_connection_bump after insert or update or delete on edge.outbound_connection
  for each statement execute function edge.bump_version();
drop trigger if exists service_credential_bump on edge.service_credential;
create trigger service_credential_bump after insert or update or delete on edge.service_credential
  for each statement execute function edge.bump_version();

-- El permiso de init.sql solo cubrió las tablas que existían cuando se creó la base.
grant select on edge.outbound_connection, edge.service_credential to fcc_gateway_ro;

-- Registro: el contrato de FCC de cada llamada de salida (direction = 'out').
alter table edge.traffic_log add column if not exists contrato text;

commit;
