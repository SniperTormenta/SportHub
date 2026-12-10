"""Импорт и выдача доступа выполняются администратором сервера."""
import argparse
import getpass
import json
from pathlib import Path
from psycopg.types.json import Jsonb
from app import connect, init_db, validate, clean, password_hash


def main():
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest='command', required=True)
    imp = sub.add_parser('import')
    imp.add_argument('file')
    account = sub.add_parser('account')
    account.add_argument('tournament_id')
    account.add_argument('login')
    account.add_argument('--role', choices=['owner', 'editor'], default='editor')
    grant = sub.add_parser('grant-create')
    grant.add_argument('login')
    grant.add_argument('--disable', action='store_true')
    access = sub.add_parser('access')
    access.add_argument('tournament_id')
    access.add_argument('login')
    access.add_argument('--role', choices=['owner', 'editor'], default='editor')
    access.add_argument('--remove', action='store_true')
    args = parser.parse_args()
    init_db()
    with connect() as db:
        if args.command == 'import':
            exported = json.loads(Path(args.file).read_text(encoding='utf-8-sig'))
            identifier = validate(exported)
            if not isinstance(exported.get('standings'), list) or not isinstance(exported.get('statistics'), dict):
                raise ValueError('Нужен полный JSON-экспорт SportHub.')
            # Повторный импорт намеренно запрещён: существующие данные не затираются.
            document = dict(clean(exported), id=identifier, revision=0, isPublic=exported.get('isPublic', True))
            db.execute('INSERT INTO tournaments(id, document, export) VALUES (%s,%s,%s)',
                       (identifier, Jsonb(document), Jsonb(document)))
            print('Импортирован турнир:', identifier)
        elif args.command == 'access':
            if args.remove:
                db.execute('DELETE FROM tournament_access WHERE login=%s AND tournament_id=%s',
                           (args.login.strip().lower(), args.tournament_id))
            else:
                db.execute('''INSERT INTO tournament_access VALUES (%s,%s,%s)
                    ON CONFLICT(login,tournament_id) DO UPDATE SET role=excluded.role''',
                    (args.login.strip().lower(), args.tournament_id, args.role))
            db.execute('DELETE FROM sessions WHERE login=%s', (args.login.strip().lower(),))
            print('Назначение обновлено; сессии аккаунта отозваны.')
        elif args.command == 'grant-create':
            row = db.execute('UPDATE accounts SET can_create=%s WHERE login=%s RETURNING login',
                             (not args.disable, args.login.strip().lower())).fetchone()
            if not row:
                raise ValueError('Учётная запись не найдена.')
            print('Право создания турниров обновлено.')
        else:
            password = getpass.getpass('Пароль (не менее 12 символов): ')
            if len(password) < 12 or len(password) > 256:
                raise ValueError('Длина пароля: 12–256 символов.')
            db.execute('''INSERT INTO accounts(login,password_hash,tournament_id,role) VALUES (%s,%s,%s,%s)
                ON CONFLICT(login) DO UPDATE SET password_hash=excluded.password_hash,
                tournament_id=excluded.tournament_id, role=excluded.role''',
                (args.login.strip().lower(), password_hash(password), args.tournament_id, args.role))
            db.execute('DELETE FROM sessions WHERE login=%s', (args.login.strip().lower(),))
            print('Доступ обновлён; прежние сессии отозваны.')


if __name__ == '__main__':
    main()
