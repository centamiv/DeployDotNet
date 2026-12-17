# Per-site GitHub deploy key (GitHub accepts a public key on one repository only).
# Variables: ACTION (ensure|show|test|activate|discard|remove), SITE_NAME, SITE_ROOT, REPO_URL, BRANCH,
#            KEY_NAME (file name in the key directory: <site>_ed25519, or <site>_ed25519.new while rotating)
# The key belongs to the login user, who runs git for every site.

LOGIN_HOME="$(getent passwd "$LOGIN_USER" | cut -d: -f6)"
KEY_DIR="$LOGIN_HOME/.ssh/deploydotnet"
KEY="$KEY_DIR/$KEY_NAME"
FINAL_KEY="$KEY_DIR/${SITE_NAME}_ed25519"
case "$KEY_NAME" in "${SITE_NAME}_ed25519"|"${SITE_NAME}_ed25519.new") ;; *) die "Unexpected key name: $KEY_NAME" ;; esac

ssh_command() { printf 'ssh -i %s -o IdentitiesOnly=yes' "$1"; }

print_public() {
  printf 'DD_PUBKEY=%s\n' "$(cat "$KEY.pub")"
  printf 'DD_FINGERPRINT=%s\n' "$(ssh-keygen -lf "$KEY.pub" | awk '{print $2}')"
}

case "$ACTION" in
  ensure)
    as_login_user install -d -m 0700 "$LOGIN_HOME/.ssh" "$KEY_DIR"
    if [ ! -f "$KEY" ]; then
      log "Generating the deploy key for ${SITE_NAME}"
      as_login_user ssh-keygen -q -t ed25519 -N '' -C "deploydotnet-${SITE_NAME}@$(hostname)" -f "$KEY"
    fi
    print_public
    ;;

  show)
    if [ -f "$KEY.pub" ]; then print_public; else echo "DD_NOKEY=1"; fi
    # Which key git really uses for this site right now.
    if [ -d "$SITE_ROOT/src/.git" ]; then
      printf 'DD_ACTIVE=%s\n' "$(as_login_user git -C "$SITE_ROOT/src" config --get core.sshCommand || true)"
    fi
    ;;

  test)
    [ -f "$KEY" ] || die "Deploy key not found: $KEY"
    log "Checking access to ${REPO_URL} (branch ${BRANCH}) with the deploy key"
    out="$(as_login_user env GIT_SSH_COMMAND="$(ssh_command "$KEY") -o BatchMode=yes" \
      git ls-remote --heads "$REPO_URL" 2>&1)" || { echo "$out"; die "Repository access denied with this key."; }
    branches="$(printf '%s\n' "$out" | awk '$2 ~ /^refs\/heads\// { sub(/^refs\/heads\//, "", $2); printf "%s ", $2 }')"
    case " $branches " in
      *" $BRANCH "*) log "Access OK: branch ${BRANCH} found" ;;
      *)
        # The key works: only the branch is wrong. The UI reads these markers to offer the real branches.
        echo "DD_KEY_OK=1"
        echo "DD_BRANCHES=${branches% }"
        if [ -z "$branches" ]; then warn "Access works, but the repository has no branches yet: push your code first."
        else warn "Access works, but the branch ${BRANCH} does not exist in the repository."; fi
        exit 3
        ;;
    esac
    ;;

  activate)
    [ -f "$KEY" ] || die "Deploy key not found: $KEY"
    if [ "$KEY" != "$FINAL_KEY" ]; then
      mv -f "$KEY" "$FINAL_KEY"; mv -f "$KEY.pub" "$FINAL_KEY.pub"
    fi
    if [ -d "$SITE_ROOT/src/.git" ]; then
      as_login_user git -C "$SITE_ROOT/src" config core.sshCommand "$(ssh_command "$FINAL_KEY")"
    fi
    log "Deploy key active for ${SITE_NAME}"
    ;;

  discard)
    rm -f "$KEY" "$KEY.pub"
    ;;

  remove)
    rm -f "$FINAL_KEY" "$FINAL_KEY.pub" "$FINAL_KEY.new" "$FINAL_KEY.new.pub"
    ;;

  *) die "Invalid action: $ACTION" ;;
esac
