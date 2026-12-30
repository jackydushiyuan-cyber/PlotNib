"""Optional local, disposable Git reference scenario. No user repo or CAD needed."""
from pathlib import Path
import os
import subprocess
import tempfile

def main():
    root=Path(tempfile.mkdtemp(prefix="plotnib-git-")).resolve()
    folder=root/'main'
    folder.mkdir()
    print("Synthetic Git reference",root,flush=True)
    env={k:v for k,v in os.environ.items() if not k.upper().startswith("GIT_")}
    env.update(GIT_CONFIG_NOSYSTEM='1',GIT_CONFIG_GLOBAL=os.devnull,GIT_TERMINAL_PROMPT='0',
               GIT_AUTHOR_NAME="Fixture",GIT_AUTHOR_EMAIL="fixture@example.invalid",
               GIT_COMMITTER_NAME="Fixture",GIT_COMMITTER_EMAIL="fixture@example.invalid")
    def git(*args,conflict=False):
        p=subprocess.run(['git',*args],cwd=folder,env=env,text=True,encoding='utf8',errors='replace',
                         stdin=subprocess.DEVNULL,capture_output=True,timeout=20)
        if (p.returncode!=0)!=conflict:
            raise RuntimeError(" ".join(args)+"\n"+p.stdout+p.stderr)
        return p.stdout.strip()
    def check(ok,what):
        if not ok:raise RuntimeError(what)
        print("PASS",what)
    def write(name,value):
        (folder/name).write_bytes((value+"\n").encode('utf8'))
    print(git('--version'))
    git('init','-b','main')
    for f,value in [('desk','100'),('chair','150'),('room','office')]:write(f,value)
    git('add','desk','chair','room')
    git('commit','-m','Baseline')
    base=git('rev-parse','HEAD')
    git('tag','reviewed')
    git('branch','variant')
    write('desk','400')
    git('add','desk')
    write('desk','500')
    check('MM desk' in git('status','--short') and '+400' in git('diff','--staged') and
          '+500' in git('diff'),'working tree and staged contents differ')
    git('commit','-m','Desk')
    check(git('show','HEAD:desk')=='400','commit leaves an unstaged edit')
    git('stash','push','-m','Trial')
    write('room','meeting')
    git('commit','-am','Room')
    write('room','small meeting')
    git('commit','-a','--fixup=HEAD')
    check(git('log','-1','--format=%s').startswith('fixup! '),'non-destructive correction')
    git('switch','variant')
    write('chair','200')
    git('commit','-am','Chair')
    cid=git('rev-parse','HEAD')
    write('desk','-200')
    git('commit','-am','Other desk')
    git('switch','main')
    git('cherry-pick',cid)
    check(git('show','HEAD:chair')=='200','cherry pick a change')
    git('revert','--no-edit','HEAD')
    check(git('show','HEAD:chair')=='150' and git('show','HEAD:room')=='small meeting','inverse commit keeps independent work')
    check(git('merge-base','variant','HEAD')==base,'branch base')
    git('merge','--no-edit','variant',conflict=True)
    check('UU desk' in git('status','--short') and len(git('ls-files','-u','desk').splitlines())==3,'three-way conflict')
    git('merge','--abort')
    check(git('merge-base','variant','HEAD')==base and git('show','HEAD:desk')=='400','abort does not mark the source merged')
    git('stash','apply')
    check((folder/'desk').read_text(encoding='utf8').strip()=='500' and 'Trial' in git('stash','list'),'restore keeps the stash')
    check(len(git('reflog','--oneline','-5').splitlines())==5,'trace local reference movements')
    git('commit','-am','Save main before parallel trial')
    # Parallel directories, independent staging areas and repeated merges.
    original=git('rev-parse','HEAD')
    tree=root/'draft'
    git('worktree','add','-b','draft',str(tree),original)
    def draft(*args):return git('-C',str(tree),*args)
    (tree/'chair').write_bytes(b'650\n')
    draft('add','chair')
    write('desk','720')
    check(git('diff','--name-only')=='desk' and not git('diff','--cached','--name-only') and
          draft('diff','--cached','--name-only')=='chair' and (tree/'desk').read_bytes()==b'500\n',
          'parallel directories isolate unsaved work and staging')
    draft('commit','-m','Move chair')
    check(git('rev-parse','HEAD')==original and git('merge-base','draft','main')==original,
          'worktree changes leave the primary tip in place')
    git('commit','-am','Move desk')
    git('merge','--no-edit','draft')
    check(git('show','HEAD:desk')=='720' and git('show','HEAD:chair')=='650' and
          git('rev-parse','HEAD^2')==draft('rev-parse','HEAD'),'merge retains both independent edits and records source')
    (tree/'room').write_bytes(b'library\n')
    draft('commit','-am','Change room')
    check(git('diff','--name-only','HEAD...draft')=='room','second comparison excludes already merged changes')
    git('merge','--no-edit','draft')
    git('tag','integrated')
    combined=git('rev-parse','HEAD')
    git('restore','--source='+original,'--staged','--worktree','--','desk','chair','room')
    git('commit','-m','Restore baseline as an additional commit')
    check(git('rev-parse','HEAD^{tree}')==git('rev-parse',original+'^{tree}') and
          git('rev-parse','HEAD^')==combined and draft('show','HEAD:room')=='library',
          'restore prior full content while preserving history and independent worktree')
    git('restore','--source=integrated','--staged','--worktree','--','desk','chair','room')
    git('commit','-m','Recover integrated content')
    check(git('rev-parse','HEAD^{tree}')==git('rev-parse','integrated^{tree}') and
          git('rev-parse','HEAD~2')==combined,'redo by content leaves both new commits')
    git('fsck','--full')
    check('count:' in git('count-objects','-v'),'verify object data and query storage')
    print('PASS Git reference workflow')

if __name__=='__main__':
    main()
