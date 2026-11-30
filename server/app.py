"""Сервер SportHub: PostgreSQL, вход организатора и запись с проверкой версии."""
import hashlib
import hmac
import json
import os
import secrets
import uuid
from contextlib import asynccontextmanager

import psycopg
from psycopg.rows import dict_row
from psycopg.types.json import Jsonb
from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import JSONResponse

MAX_BODY = 20 * 1024 * 1024
PRIVATE = {"organizerPasswordHash", "organizerLogin", "serverAddress", "isRemote",
           "isOrganizerRemembered", "inviteCode", "allowedUserIds"}


def connect():
    return psycopg.connect(connect_timeout=5, row_factory=dict_row)


def init_db():
    with connect() as db:
        db.execute("""
        CREATE TABLE IF NOT EXISTS tournaments (
            id UUID PRIMARY KEY, revision BIGINT NOT NULL DEFAULT 0,
            document JSONB NOT NULL, export JSONB NOT NULL,
            deleted BOOLEAN NOT NULL DEFAULT FALSE,
            updated_at TIMESTAMPTZ NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS accounts (
            login TEXT PRIMARY KEY, password_hash TEXT NOT NULL,
            tournament_id UUID NOT NULL REFERENCES tournaments(id),
            role TEXT NOT NULL CHECK (role IN ('owner','editor')));
        CREATE TABLE IF NOT EXISTS sessions (
            token_hash TEXT PRIMARY KEY, login TEXT NOT NULL REFERENCES accounts(login) ON DELETE CASCADE,
            expires_at TIMESTAMPTZ NOT NULL);
        CREATE TABLE IF NOT EXISTS history (
            id BIGSERIAL PRIMARY KEY, tournament_id UUID NOT NULL REFERENCES tournaments(id),
            revision BIGINT NOT NULL, document JSONB NOT NULL, export JSONB NOT NULL,
            actor TEXT NOT NULL, saved_at TIMESTAMPTZ NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS login_limits (
            key TEXT PRIMARY KEY, attempts INTEGER NOT NULL, reset_at TIMESTAMPTZ NOT NULL);
        """)


def password_hash(password, salt=None):
    salt = salt or secrets.token_hex(16)
    digest = hashlib.pbkdf2_hmac('sha256', password.encode(), salt.encode(), 600000).hex()
    return salt + ':' + digest


def verify_password(password, stored):
    return hmac.compare_digest(password_hash(password, stored.split(':')[0]), stored)


def clean(value):
    if isinstance(value, dict):
        return {k: clean(v) for k, v in value.items() if k not in PRIVATE}
    if isinstance(value, list):
        return [clean(v) for v in value]
    return value


def validate(document):
    if not isinstance(document, dict):
        raise HTTPException(422, 'Ожидается объект турнира.')
    try:
        identifier = str(uuid.UUID(document['id']))
    except (KeyError, ValueError, TypeError, AttributeError):
        raise HTTPException(422, 'Некорректный ID турнира.')
    if not isinstance(document.get('name'), str) or not document['name'].strip():
        raise HTTPException(422, 'Укажите название турнира.')
    for key, limit, id_key in [('teams', 500, 'id'), ('matches', 20000, 'Id')]:
        items = document.get(key)
        if not isinstance(items, list) or len(items) > limit:
            raise HTTPException(422, 'Некорректный список ' + key)
        ids = []
        try:
            for item in items:
                ids.append(str(uuid.UUID(item[id_key])))
        except (KeyError, ValueError, TypeError, AttributeError):
            raise HTTPException(422, 'Некорректные ID в ' + key)
        if len(ids) != len(set(ids)):
            raise HTTPException(422, 'Повторяющиеся ID в ' + key)
    return identifier


@asynccontextmanager
async def lifespan(app):
    init_db()
    yield


app = FastAPI(title='SportHub', docs_url=None, redoc_url=None, openapi_url=None, lifespan=lifespan)


@app.middleware('http')
async def guard(request: Request, call_next):
    # Ограничиваем также поток без Content-Length, до разбора JSON.
    body = bytearray()
    async for chunk in request.stream():
        body.extend(chunk)
        if len(body) > MAX_BODY:
            return JSONResponse({'detail': 'Слишком большой запрос.'}, 413)
    request._body = bytes(body)
    response = await call_next(request)
    response.headers['Cache-Control'] = 'no-store'
    response.headers['X-Content-Type-Options'] = 'nosniff'
    return response


async def object_body(request):
    try:
        value = await request.json()
    except (ValueError, UnicodeError):
        raise HTTPException(400, 'Некорректный JSON.')
    if not isinstance(value, dict):
        raise HTTPException(422, 'Ожидается объект JSON.')
    return value


def token_hash(request):
    header = request.headers.get('authorization', '')
    return hashlib.sha256(header[7:].encode()).hexdigest() if header.startswith('Bearer ') else ''


def identity(db, request, tournament_id):
    row = db.execute("""SELECT a.* FROM sessions s JOIN accounts a USING(login)
        WHERE s.token_hash=%s AND s.expires_at>now() AND a.tournament_id=%s""",
        (token_hash(request), tournament_id)).fetchone()
    if not row:
        raise HTTPException(401, 'Войдите как организатор. Сессия могла истечь.')
    return row


def get_row(db, tournament_id):
    try:
        identifier = uuid.UUID(tournament_id)
    except ValueError:
        raise HTTPException(404, 'Турнир не найден.')
    row = db.execute('SELECT * FROM tournaments WHERE id=%s AND NOT deleted', (identifier,)).fetchone()
    if not row:
        raise HTTPException(404, 'Турнир не найден.')
    return row


def readable(db, request, row):
    if row['document'].get('isPublic', True) is not True:
        identity(db, request, row['id'])


@app.get('/sporthub/api/health')
def health():
    with connect() as db:
        db.execute('SELECT 1')
    return {'status': 'ok', 'database': 'postgresql'}


@app.get('/sporthub/api/tournaments')
def tournaments():
    with connect() as db:
        rows = db.execute("SELECT id, revision, document FROM tournaments WHERE NOT deleted AND document->'isPublic'='true'::jsonb ORDER BY updated_at DESC").fetchall()
    return [dict(clean(row['document']), revision=row['revision']) for row in rows]


@app.get('/sporthub/api/exports')
def site_exports():
    with connect() as db:
        rows = db.execute("SELECT revision, export FROM tournaments WHERE NOT deleted AND document->'isPublic'='true'::jsonb ORDER BY updated_at DESC").fetchall()
    return [dict(clean(row['export']), revision=row['revision']) for row in rows]


@app.get('/sporthub/api/tournaments/{tournament_id}')
def tournament(tournament_id: str, request: Request):
    with connect() as db:
        row = get_row(db, tournament_id)
        readable(db, request, row)
    return dict(clean(row['document']), revision=row['revision'])


@app.get('/sporthub/api/tournaments/{tournament_id}/export')
def export(tournament_id: str, request: Request):
    with connect() as db:
        row = get_row(db, tournament_id)
        readable(db, request, row)
    return JSONResponse(dict(clean(row['export']), revision=row['revision']), headers={
        'Content-Disposition': 'attachment; filename="tournament-' + str(row['id']) + '.json"'})


@app.post('/sporthub/api/tournaments/{tournament_id}/session')
async def login(tournament_id: str, request: Request):
    body = await object_body(request)
    login_name = str(body.get('login', '')).strip().lower()[:150]
    password = body.get('password', '')
    remember = body.get('remember', False)
    if type(remember) is not bool:
        raise HTTPException(422, 'Некорректный параметр запоминания.')
    if not isinstance(password, str) or len(password) > 256:
        raise HTTPException(422, 'Некорректный пароль.')
    ip = request.client.host if request.client else ''
    keys = [hashlib.sha256(value.encode()).hexdigest() for value in ['ip:' + ip, 'login:' + login_name]]
    # Счётчик фиксируется отдельно, чтобы отказ авторизации не откатывал лимит.
    with connect() as db:
        db.execute('DELETE FROM login_limits WHERE reset_at<now()')
        counts = [db.execute("""INSERT INTO login_limits VALUES (%s,1,now()+interval '10 minutes')
            ON CONFLICT(key) DO UPDATE SET attempts=login_limits.attempts+1 RETURNING attempts""", (key,)).fetchone()['attempts'] for key in keys]
    if counts[0] > 40 or counts[1] > 10:
        raise HTTPException(429, 'Слишком много попыток. Повторите через 10 минут.')
    with connect() as db:
        row = get_row(db, tournament_id)
        account = db.execute('SELECT * FROM accounts WHERE login=%s AND tournament_id=%s', (login_name, row['id'])).fetchone()
        stored = account['password_hash'] if account else password_hash('invalid-account', '0'*32)
        valid = verify_password(password, stored)
        if not account or not valid:
            raise HTTPException(401, 'Неверный логин или пароль.')
        db.execute('DELETE FROM sessions WHERE expires_at<now()')
        db.execute('DELETE FROM login_limits WHERE key=%s', (keys[1],))
        token = secrets.token_urlsafe(32)
        db.execute("INSERT INTO sessions VALUES (%s,%s,CASE WHEN %s THEN 'infinity'::timestamptz ELSE now()+interval '8 hours' END)",
                   (hashlib.sha256(token.encode()).hexdigest(), login_name, remember))
    return {'token': token, 'expiresIn': None if remember else 28800, 'role': account['role']}


@app.get('/sporthub/api/tournaments/{tournament_id}/session')
def check_session(tournament_id: str, request: Request):
    with connect() as db:
        row = get_row(db, tournament_id)
        account = identity(db, request, row['id'])
    return {'role': account['role']}


@app.delete('/sporthub/api/tournaments/{tournament_id}/session')
def logout(tournament_id: str, request: Request):
    with connect() as db:
        db.execute('DELETE FROM sessions WHERE token_hash=%s', (token_hash(request),))
    return {'ok': True}


@app.put('/sporthub/api/tournaments/{tournament_id}')
async def save(tournament_id: str, request: Request):
    body = await object_body(request)
    document, exported = body.get('document'), body.get('export')
    identifier = validate(document)
    if identifier != tournament_id or validate(exported) != identifier:
        raise HTTPException(422, 'ID документа и экспорта должны совпадать.')
    if document.get('teams') != exported.get('teams') or document.get('matches') != exported.get('matches'):
        # Экспорт клонирует часть полей модели; проверяем устойчивые ID ниже.
        for key, id_key in [('teams', 'id'), ('matches', 'Id')]:
            if [x[id_key] for x in document[key]] != [x[id_key] for x in exported[key]]:
                raise HTTPException(422, 'Состав экспорта не соответствует документу.')
    if not isinstance(exported.get('standings'), list) or not isinstance(exported.get('statistics'), dict):
        raise HTTPException(422, 'Нужен полный экспорт таблицы и статистики.')
    revision = document.get('revision')
    if type(revision) is not int or revision < 0:
        raise HTTPException(422, 'Нужна версия турнира.')
    with connect() as db:
        account = identity(db, request, identifier)
        row = db.execute('SELECT * FROM tournaments WHERE id=%s AND NOT deleted FOR UPDATE', (identifier,)).fetchone()
        if not row:
            raise HTTPException(404, 'Турнир не найден.')
        if row['revision'] != revision:
            raise HTTPException(409, 'Турнир изменён. Обновите данные и повторите ввод.')
        if account['role'] != 'owner' and document.get('isPublic', True) != row['document'].get('isPublic', True):
            raise HTTPException(403, 'Публикацию меняет только владелец.')
        db.execute('INSERT INTO history(tournament_id,revision,document,export,actor) VALUES (%s,%s,%s,%s,%s)',
                   (identifier, revision, Jsonb(row['document']), Jsonb(row['export']), account['login']))
        document = dict(clean(document), revision=revision+1)
        exported = dict(clean(exported), revision=revision+1, isPublic=document.get('isPublic', True))
        db.execute('UPDATE tournaments SET document=%s, export=%s, revision=revision+1, updated_at=now() WHERE id=%s',
                   (Jsonb(document), Jsonb(exported), identifier))
        db.execute('''DELETE FROM history WHERE tournament_id=%s AND id NOT IN
            (SELECT id FROM history WHERE tournament_id=%s ORDER BY id DESC LIMIT 100)''', (identifier, identifier))
    return {'revision': revision+1}


@app.delete('/sporthub/api/tournaments/{tournament_id}')
async def delete(tournament_id: str, request: Request):
    body = await object_body(request)
    with connect() as db:
        row = get_row(db, tournament_id)
        account = identity(db, request, row['id'])
        if account['role'] != 'owner':
            raise HTTPException(403, 'Удаление доступно только владельцу.')
        changed = db.execute('UPDATE tournaments SET deleted=TRUE WHERE id=%s AND revision=%s RETURNING id',
                             (row['id'], body.get('revision'))).fetchone()
        if not changed:
            raise HTTPException(409, 'Турнир изменён. Обновите данные.')
    return {'ok': True}
