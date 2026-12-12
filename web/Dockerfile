FROM node:24-alpine AS build
WORKDIR /app/web
COPY design/package.json ../design/
COPY design/assets ../design/assets/
COPY design/system ../design/system/
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN npm ci
COPY web/ .
RUN npm run build

FROM nginx:stable-alpine
COPY web/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/web/dist /usr/share/nginx/html
EXPOSE 80
