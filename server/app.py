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
from fastapi import Depends, FastAPI, HTTPException, Request
from fastapi.responses import JSONResponse
from starlette.concurrency import run_in_threadpool

MAX_BODY = 20 * 1024 * 1024
PRIVATE = {"organizerPasswordHash", "organizerLogin", "serverAddress", "isRemote",
           "isOrganizerRemembered", "inviteCode", "allowedUserIds"}
PRIVATE = {key.casefold() for key in PRIVATE}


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
        ALTER TABLE accounts ADD COLUMN IF NOT EXISTS can_create BOOLEAN NOT NULL DEFAULT FALSE;
        CREATE TABLE IF NOT EXISTS tournament_access (
            login TEXT NOT NULL REFERENCES accounts(login) ON DELETE CASCADE,
            tournament_id UUID NOT NULL REFERENCES tournaments(id),
            role TEXT NOT NULL CHECK (role IN ('owner','editor')),
            PRIMARY KEY(login,tournament_id));
        """)


def password_hash(password, salt=None):
    salt = salt or secrets.token_hex(16)
    digest = hashlib.pbkdf2_hmac('sha256', password.encode(), salt.encode(), 600000).hex()
    return salt + ':' + digest


def verify_password(password, stored):
    return hmac.compare_digest(password_hash(password, stored.split(':')[0]), stored)


# Одинаковая стоимость проверки существующего и неизвестного аккаунта.
DUMMY_PASSWORD_HASH = password_hash('invalid-account', '0' * 32)


def clean(value):
    if isinstance(value, dict):
        return {k: clean(v) for k, v in value.items() if k.casefold() not in PRIVATE}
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
    if type(document.get('isPublic', True)) is not bool:
        raise HTTPException(422, 'Параметр isPublic должен быть логическим.')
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


def validate_payload(body):
    document, exported = body.get('document'), body.get('export')
    identifier = validate(document)
    if validate(exported) != identifier:
        raise HTTPException(422, 'ID документа и экспорта должны совпадать.')
    # Экспорт клонирует часть полей модели; сравниваем устойчивые ID.
    for key, id_key in [('teams', 'id'), ('matches', 'Id')]:
        if [uuid.UUID(x[id_key]) for x in document[key]] != [uuid.UUID(x[id_key]) for x in exported[key]]:
            raise HTTPException(422, 'Состав экспорта не соответствует документу.')
    if not isinstance(exported.get('standings'), list) or not isinstance(exported.get('statistics'), dict):
        raise HTTPException(422, 'Нужен полный экспорт таблицы и статистики.')
    return identifier, document, exported


def validate_revision(value):
    # bool является подклассом int, но не версией. Значение должно помещаться в BIGINT.
    if type(value) is not int or not 0 <= value < 9223372036854775807:
        raise HTTPException(422, 'Нужна корректная версия турнира.')
    return value


@asynccontextmanager
async def lifespan(app):
    await run_in_threadpool(init_db)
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


async def object_body(request: Request):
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
    row = db.execute("""SELECT a.login, CASE WHEN a.role='owner' THEN 'owner'
        ELSE COALESCE(x.role, a.role) END AS role
        FROM sessions s JOIN accounts a USING(login)
        LEFT JOIN tournament_access x ON x.login=a.login AND x.tournament_id=%s
        WHERE s.token_hash=%s AND s.expires_at>now()
        AND (a.role='owner' OR a.tournament_id=%s OR x.login IS NOT NULL)""",
        (tournament_id, token_hash(request), tournament_id)).fetchone()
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
def login(tournament_id: str, request: Request, body: dict = Depends(object_body)):
    login_name = body.get('login', '')
    if not isinstance(login_name, str) or not 1 <= len(login_name.strip()) <= 150:
        raise HTTPException(422, 'Некорректный логин.')
    login_name = login_name.strip().lower()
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
        if tournament_id is not None:
            tournament_id = get_row(db, tournament_id)['id']
        account = db.execute('SELECT * FROM accounts WHERE login=%s', (login_name,)).fetchone()
        stored = account['password_hash'] if account else DUMMY_PASSWORD_HASH
        valid = verify_password(password, stored)
        if not account or not valid:
            raise HTTPException(401, 'Неверный логин или пароль.')
        if tournament_id is None:
            if account['role'] != 'owner' and not account['can_create']:
                raise HTTPException(403, 'Создание турниров не разрешено администратором.')
        role = account['role']
        if tournament_id is not None and role != 'owner':
            access = db.execute('SELECT role FROM tournament_access WHERE login=%s AND tournament_id=%s',
                                (login_name, tournament_id)).fetchone()
            if access:
                role = access['role']
            elif account['tournament_id'] != tournament_id:
                raise HTTPException(403, 'Нет доступа к этому турниру.')
        db.execute('DELETE FROM sessions WHERE expires_at<now()')
        db.execute('DELETE FROM login_limits WHERE key=%s', (keys[1],))
        token = secrets.token_urlsafe(32)
        db.execute("INSERT INTO sessions VALUES (%s,%s,CASE WHEN %s THEN 'infinity'::timestamptz ELSE now()+interval '8 hours' END)",
                   (hashlib.sha256(token.encode()).hexdigest(), login_name, remember))
    return {'token': token, 'expiresIn': None if remember else 28800, 'role': role}


@app.post('/sporthub/api/session')
def creator_login(request: Request, body: dict = Depends(object_body)):
    return login(None, request, body)


@app.post('/sporthub/api/tournaments')
def create_tournament(request: Request, body: dict = Depends(object_body)):
    identifier, document, exported = validate_payload(body)
    with connect() as db:
        account = db.execute('''SELECT a.* FROM sessions s JOIN accounts a USING(login)
            WHERE s.token_hash=%s AND s.expires_at>now()''', (token_hash(request),)).fetchone()
        if not account:
            raise HTTPException(401, 'Войдите в серверную учётную запись.')
        if account['role'] != 'owner' and not account['can_create']:
            raise HTTPException(403, 'Создание турниров не разрешено.')
        document = dict(clean(document), id=identifier, revision=0, isPublic=document.get('isPublic', True))
        exported = dict(clean(exported), id=identifier, revision=0, isPublic=document['isPublic'])
        created = db.execute('''INSERT INTO tournaments(id,document,export) VALUES (%s,%s,%s)
            ON CONFLICT(id) DO NOTHING RETURNING id''', (identifier, Jsonb(document), Jsonb(exported))).fetchone()
        if not created:
            raise HTTPException(409, 'Турнир с таким ID уже существует.')
        # Назначенный организатор получает права владельца только созданного им турнира.
        db.execute('INSERT INTO tournament_access VALUES (%s,%s,%s)', (account['login'], identifier, 'owner'))
    return {'revision': 0}


def site_authorized(request):
    expected = os.environ.get('SPORTHUB_SITE_TOKEN', '')
    supplied = request.headers.get('X-SportHub-Site-Token', '')
    if not expected or not hmac.compare_digest(expected, supplied):
        raise HTTPException(401, 'Нет доступа к интеграции сайта.')


@app.get('/sporthub/api/internal/tournaments')
def site_tournaments(request: Request):
    site_authorized(request)
    with connect() as db:
        rows = db.execute('''SELECT id, revision, document->>'name' AS name, document->>'type' AS type,
            document->>'startDate' AS start_date FROM tournaments
            WHERE NOT deleted AND document->'isPublic'='true'::jsonb ORDER BY updated_at DESC''').fetchall()
    return [{'id': str(r['id']), 'name': r['name'], 'type': r['type'], 'startDate': r['start_date'], 'revision': r['revision']} for r in rows]


@app.post('/sporthub/api/internal/exports')
def linked_exports(request: Request, body: dict = Depends(object_body)):
    site_authorized(request)
    ids = body.get('ids')
    if not isinstance(ids, list) or len(ids)>100:
        raise HTTPException(422, 'Укажите до 100 ID турниров.')
    try:
        ids = [uuid.UUID(i) for i in ids]
    except (ValueError, TypeError, AttributeError):
        raise HTTPException(422, 'Некорректный ID турнира.')
    with connect() as db:
        rows = db.execute("""SELECT id, revision, export FROM tournaments WHERE id=ANY(%s)
            AND NOT deleted AND document->'isPublic'='true'::jsonb""", (ids,)).fetchall()
    return {str(r['id']): dict(clean(r['export']), revision=r['revision']) for r in rows}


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
def save(tournament_id: str, request: Request, body: dict = Depends(object_body)):
    identifier, document, exported = validate_payload(body)
    try:
        path_id = str(uuid.UUID(tournament_id))
    except ValueError:
        raise HTTPException(404, 'Турнир не найден.')
    if identifier != path_id:
        raise HTTPException(422, 'ID документа и экспорта должны совпадать.')
    revision = validate_revision(document.get('revision'))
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
        document = dict(clean(document), id=identifier, revision=revision+1, isPublic=document.get('isPublic', True))
        exported = dict(clean(exported), id=identifier, revision=revision+1, isPublic=document['isPublic'])
        db.execute('UPDATE tournaments SET document=%s, export=%s, revision=revision+1, updated_at=now() WHERE id=%s',
                   (Jsonb(document), Jsonb(exported), identifier))
        db.execute('''DELETE FROM history WHERE tournament_id=%s AND id NOT IN
            (SELECT id FROM history WHERE tournament_id=%s ORDER BY id DESC LIMIT 100)''', (identifier, identifier))
    return {'revision': revision+1}


@app.delete('/sporthub/api/tournaments/{tournament_id}')
def delete(tournament_id: str, request: Request, body: dict = Depends(object_body)):
    revision = validate_revision(body.get('revision'))
    with connect() as db:
        row = get_row(db, tournament_id)
        account = identity(db, request, row['id'])
        if account['role'] != 'owner':
            raise HTTPException(403, 'Удаление доступно только владельцу.')
        changed = db.execute('UPDATE tournaments SET deleted=TRUE, updated_at=now() WHERE id=%s AND revision=%s AND NOT deleted RETURNING id',
                             (row['id'], revision)).fetchone()
        if not changed:
            raise HTTPException(409, 'Турнир изменён. Обновите данные.')
    return {'ok': True}
