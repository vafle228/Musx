-include .env
RUN_DOCKER_COMPOSE = docker compose -f docker-compose.yml -f docker-compose.${ENV}.yml

all: build down up

build:
	$(RUN_DOCKER_COMPOSE) build --no-cache

up:
	$(RUN_DOCKER_COMPOSE) up -d

down:
	$(RUN_DOCKER_COMPOSE) down

bash:
	$(RUN_DOCKER_COMPOSE) run --rm musx bash

makemigrations:
	$(RUN_DOCKER_COMPOSE) run --rm --volume=$(CURDIR)/server/Musx.Infrastructure/Database/Migrations:/src/server/Musx.Infrastructure/Database/Migrations \
	musx bash -c "dotnet ef migrations add $(name) -o ./Database/Migrations/ -p ./server/Musx.Infrastructure -s ./server/Musx.Api" 

migrate:
	$(RUN_DOCKER_COMPOSE) run --rm --volume=$(CURDIR)/server/Musx.Infrastructure/Database/Migrations:/src/server/Musx.Infrastructure/Database/Migrations \
	musx bash -c "dotnet ef database update -p ./server/Musx.Infrastructure -s ./server/Musx.Api"