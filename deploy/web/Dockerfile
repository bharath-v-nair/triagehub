# Web image: nginx serves the app and forwards /api and /health to the API (same origin).
# Until step 1.7 builds the Angular app, it serves a placeholder page.
FROM nginxinc/nginx-unprivileged:1.29-alpine
COPY deploy/web/nginx.conf /etc/nginx/conf.d/default.conf
COPY deploy/web/placeholder/ /usr/share/nginx/html/
EXPOSE 8080
