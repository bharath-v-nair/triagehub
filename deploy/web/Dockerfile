# Web image: builds the Angular app (web/), then nginx serves it and forwards /api and /health to the API (same origin).
FROM node:24-alpine AS build
WORKDIR /repo/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
# The app imports the step 1.1 tokens and UI kit from design/.
COPY design/tokens/generated/ /repo/design/tokens/generated/
COPY design/src/kit.css /repo/design/src/kit.css
COPY web/ ./
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.29-alpine
COPY deploy/web/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /repo/web/dist/triagehub-web/browser/ /usr/share/nginx/html/
EXPOSE 8080
