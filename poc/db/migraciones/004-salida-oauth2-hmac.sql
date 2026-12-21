-- Salida: dos estrategias nuevas hacia el ERP (CAMBIOS-GATEWAY-8, 3.8). Se puede correr más de una vez.
--   oauth2_cc: client credentials. auth_settings {"token_url","client_id","scope"}; el client_secret va en secret_ref.
--   hmac:      firma hex(HMAC-SHA256(secreto, timestamp + "." + cuerpo)). auth_settings {"header","timestamp_header","prefix"}.
-- No tiene secretos.
begin;

alter table edge.outbound_connection drop constraint if exists outbound_connection_auth_strategy_check;
alter table edge.outbound_connection add constraint outbound_connection_auth_strategy_check
  check (auth_strategy in ('api_key','bearer','basic','none','oauth2_cc','hmac'));

commit;
