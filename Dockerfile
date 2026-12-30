# Stage 1: Build React Web Admin
FROM node:20-alpine AS admin-builder
WORKDIR /app/admin

COPY admin/package.json admin/package-lock.json ./
RUN npm ci

COPY admin/ ./
ARG VITE_API_BASE_URL=http://localhost:5000/api
ARG VITE_WS_URL=ws://localhost:5000/ws
ARG VITE_ADMIN_API_KEY=
ENV VITE_API_BASE_URL=$VITE_API_BASE_URL \
    VITE_WS_URL=$VITE_WS_URL \
    VITE_ADMIN_API_KEY=$VITE_ADMIN_API_KEY

RUN npm run build

# Stage 2: Production Server + Web Admin Runtime
FROM node:20-alpine AS runtime
WORKDIR /app

ENV NODE_ENV=production \
    MONGOMS_DISABLE_POSTINSTALL=1 \
    PORT=5000

COPY server/package.json server/package-lock.json ./server/
RUN cd server && npm ci --omit=dev

COPY server/src ./server/src
COPY --from=admin-builder /app/admin/dist ./admin/dist

# Copy only the authentic JSON catalogs consumed by server/src/index.js
COPY Assets/Resources/Pokedex/pokedex_database.json ./Assets/Resources/Pokedex/pokedex_database.json
COPY Assets/Resources/GameData/bag_database.json \
     Assets/Resources/GameData/stickers_database.json \
     Assets/Resources/GameData/menu_database.json \
     Assets/Resources/GameData/activities_database.json \
     Assets/Resources/GameData/seven_day_gift_database.json \
     Assets/Resources/GameData/story_quests_database.json \
     Assets/Resources/GameData/skills_pro_database.json \
     Assets/Resources/GameData/character_extra_database.json \
     ./Assets/Resources/GameData/

WORKDIR /app/server
EXPOSE 5000

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
  CMD wget -qO- http://127.0.0.1:5000/api/health || exit 1

CMD ["node", "src/index.js"]
