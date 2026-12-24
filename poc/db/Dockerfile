# Imagen que crea o actualiza la base de UAT (k8s/base-datos.yaml). Solo tiene SQL: ni datos de la demo ni contraseñas.
#   docker build -t fcc-gateway-base db      (desde la carpeta poc)
FROM postgres:17-alpine
COPY init.sql /fcc/
COPY migraciones/ /fcc/migraciones/
COPY uat/ /fcc/uat/
USER 70
ENTRYPOINT ["sh", "/fcc/uat/crear-base.sh"]
