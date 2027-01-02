# rs.py <file> [from this text]: source of the original without comments, drawing and effects, in short
import re,subprocess,sys,os
t=subprocess.run(['python3',os.path.join(os.path.dirname(os.path.abspath(__file__)),'rd.py'),sys.argv[1]],capture_output=True,text=True).stdout
if len(sys.argv)>2: t=t[t.index(sys.argv[2]):]
t=re.sub(r'C?G?_?(?:CG|C|E)_GENERALPARMS(?:\(\w+\))?\.m(\w+?)(?:\.mValue|\(\))?(?=\W)',r'G.\1',t); t=re.sub(r'C?G?_?(?:CG|C)_PROPERPARMS(?:\(\w+\))?\.m(\w+?)(?:\.mValue|\(\))?(?=\W)',r'P.\1',t)
t=re.sub(r'EnemyBase\* enemy','e',t); t=re.sub(r', StateArg\* stateArg','',t); t=t.replace('EnemyFunc::','').replace(', nullptr, nullptr, nullptr','').replace('mCurAnim->mIsPlaying && ','PLAY&').replace('mCurAnim->mType == KEYEVENT_','KEY==').replace('mTargetVelocity = Vector3f(0.0f)','STOP').replace('EB_','')
t=re.sub(r'(\w+)->PLAY&\1->KEY==',r'KEY==',t)
skip=re.compile(r'fx|Fx|efx|Efx|FX|Effect|startSound|Shadow|shadow|DebugDraw|DirectDraw|mSize|rumble|Obj\* \w+ *= OBJ|PSStart|^#|ENDMSG')
out=[]
for l in t.split('\n'):
    if skip.search(l) and not l.startswith('void') : continue
    l=re.sub(r'^( *)',lambda m:m[1][:6],l); l=re.sub(r'  +(?==)',' ',l)
    out.append(l.rstrip())
t='\n'.join(out); t=re.sub(r'void [^\n]*\n\{\n\}\n','',t); t=re.sub(r'\n( *)\{\n',' {\n',t); t=re.sub(r'\{\n *return;\n *\}','{return}',t); t=re.sub(r'\n\n+','\n',t); t=re.sub(r';\n *return;\n *\}',r'; return }',t); t=re.sub(r'\{\n *([^\n{}]*)\n *\}',r'{ \1 }',t)
print(t)
