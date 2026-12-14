# Prints one line per service: KIND|installed(0/1)|version|source|state

pkg_version() { { dpkg-query -W -f='${Status}|${Version}\n' "$1" 2>/dev/null || true; } | awk -F'|' '$1=="install ok installed"{print $2}'; }
unit_state() { systemctl is-active "$1" 2>/dev/null || true; }

# PostgreSQL: server packages are postgresql-<major>
pg_majors=""; pg_source=""; pg_version=""
for p in $(dpkg-query -W -f='${Package}\n' 'postgresql-[0-9]*' 2>/dev/null | grep -E '^postgresql-[0-9]+$' || true); do
  v="$(pkg_version "$p")"; [ -n "$v" ] || continue
  pg_majors="${pg_majors:+$pg_majors,}${p#postgresql-}"
  pg_version="${pg_version:+$pg_version,}$(echo "$v" | sed -E 's/^[0-9]+://; s/-.*//')"
  case "$v" in *pgdg*) pg_source="PGDG";; *) pg_source="${pg_source:-Ubuntu}";; esac
done
if [ -n "$pg_majors" ]; then
  echo "PostgreSql|1|${pg_version}|${pg_source}|$(unit_state postgresql)"
else
  echo "PostgreSql|0|||"
fi

v="$(pkg_version mariadb-server)"
if [ -n "$v" ]; then
  case "$v" in *maria*) src="mariadb.org";; *) src="Ubuntu";; esac
  echo "MariaDb|1|$(echo "$v" | sed -E 's/^[0-9]+://; s/[-+].*//')|${src}|$(unit_state mariadb)"
else
  echo "MariaDb|0|||"
fi

v="$(pkg_version mssql-server)"
if [ -n "$v" ]; then
  echo "SqlServer|1|$(echo "$v" | sed -E 's/-.*//')|Microsoft|$(unit_state mssql-server)"
else
  echo "SqlServer|0|||"
fi

v="$(pkg_version redis-server)"
if [ -n "$v" ]; then
  case "$v" in *rl*) src="redis.io";; *) src="Ubuntu";; esac
  echo "Redis|1|$(echo "$v" | sed -E 's/^[0-9]+://; s/-.*//')|${src}|$(unit_state redis-server)"
else
  echo "Redis|0|||"
fi
