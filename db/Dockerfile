# Postgres 16 op Alpine (zoals voorheen, zodat een bestaand datavolume blijft werken) met pgvector erbij,
# voor zoeken op betekenis. De extensie wordt hier gebouwd; de migratie zet hem aan (CREATE EXTENSION vector).
FROM postgres:16-alpine

ARG PGVECTOR_VERSION=v0.8.1

RUN apk add --no-cache --virtual .build-deps git build-base \
 && git clone --branch ${PGVECTOR_VERSION} --depth 1 https://github.com/pgvector/pgvector.git /tmp/pgvector \
 && cd /tmp/pgvector && make with_llvm=no OPTFLAGS="" && make with_llvm=no install \
 && cd / && rm -rf /tmp/pgvector \
 && apk del .build-deps
