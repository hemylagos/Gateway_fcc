-- Migración para una base creada con la versión anterior de init.sql (antes del 2026-12-16).
-- Una base nueva no la necesita: init.sql ya trae estos cambios.
-- Uso, desde la carpeta poc:
--   Get-Content db\migraciones\001-cambios-gateway.sql -Raw | docker compose exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d fcc
begin;

-- WhatsApp por número (phone_number_id); el WABA queda para eventos sin número.
alter table edge.channel_binding add column if not exists id_type text not null default 'account';
alter table edge.channel_binding drop constraint if exists channel_binding_id_type_check;
alter table edge.channel_binding add constraint channel_binding_id_type_check
  check (id_type in ('account','phone_number'));
alter table edge.channel_binding drop constraint channel_binding_pkey;
alter table edge.channel_binding add primary key (channel, id_type, external_id);

insert into edge.channel_binding (channel, id_type, external_id, tenant_id, active) values
  ('whatsapp', 'phone_number', '110000000000001', '11111111-1111-1111-1111-111111111111', true),
  ('whatsapp', 'phone_number', '220000000000002', '22222222-2222-2222-2222-222222222222', true)
on conflict do nothing;

-- Tiempo máximo de inactividad por cluster (conexiones largas como SignalR necesitan más de 5 s).
alter table edge.cluster add column if not exists activity_timeout_ms int not null default 5000;

-- JWT en la API.
alter table edge.route drop constraint if exists route_auth_mode_check;
alter table edge.route add constraint route_auth_mode_check
  check (auth_mode in ('meta_signature','api_key','jwt','jwt_or_api_key','connection','none'));
update edge.route set auth_mode = 'jwt_or_api_key' where route_id = 'api-v1';

commit;
