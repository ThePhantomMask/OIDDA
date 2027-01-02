"""Makes the project of the game that RealTest.cs needs, from nothing but this repository.

    python make_project.py <a new folder> [--driver tls|enet] [--competitive]

Then cook it with a preset: FlaxEditor.exe -project <folder> -headless -null -mute -std -build=Windows (or -build=Linux, with the Linux package of Flax). The game is in Output/Windows or Output/Linux.
"""
import argparse,base64,json,os,shutil,uuid,zlib
here=os.path.dirname(os.path.abspath(__file__)); repo=os.path.dirname(os.path.dirname(here))
a=argparse.ArgumentParser(); a.add_argument('folder'); a.add_argument('--driver',choices=('tls','enet'),default='enet'); a.add_argument('--competitive',action='store_true'); a=a.parse_args()
out=os.path.abspath(a.folder); os.makedirs(out) # a new folder: nothing of somebody else is replaced
ID=lambda name: uuid.uuid5(uuid.NAMESPACE_URL,'oidda-real-test/'+name).hex
def write(path,text):
    path=os.path.join(out,path); os.makedirs(os.path.dirname(path),exist_ok=True)
    with open(path,'w',encoding='utf-8',newline='\n') as f: f.write(text)
def asset(path,kind,data): write('Content/'+path,json.dumps({'ID':ID(path),'TypeName':kind,'EngineBuild':7015,'Data':data},indent=1))
S='FlaxEditor.Content.Settings.'

# The game and the plugin.
write('OIDDARealTest.flaxproj',json.dumps({'Name':'OIDDARealTest','Version':'1.0','Company':'OIDDA','Copyright':'','GameTarget':'GameTarget','EditorTarget':'GameEditorTarget',
    'References':[{'Name':'$(EnginePath)/Flax.flaxproj'},{'Name':'$(ProjectPath)/Plugins/OIDDA/OIDDA.flaxproj'}],'DefaultScene':ID('Real.scene'),'MinEngineVersion':'0.0.6194'},indent=1))
for target,base in (('GameTarget','GameProjectTarget'),('GameEditorTarget','GameProjectEditorTarget')):
    write(f'Source/{target}.Build.cs',f'using Flax.Build;\n\npublic class {target} : {base}\n{{\n    public override void Init()\n    {{\n        base.Init();\n        Modules.Add("Game");\n    }}\n}}\n')
os.makedirs(out+'/Source/Game')
for f in ('RealTest.cs','Game.Build.cs'): shutil.copy(f'{here}/{f}',f'{out}/Source/Game/{f}')
plugin=out+'/Plugins/OIDDA'; shutil.copytree(repo+'/Source',plugin+'/Source',ignore=shutil.ignore_patterns('*.csproj','*.Gen.*','obj')); shutil.copy(repo+'/OIDDA.flaxproj',plugin)


os.makedirs(out+'/Content')
# A GameplayGlobals with EnemyDamage (50) and Health (100), as the editor saves it: the only asset that is not text, 492 bytes.
GLOBALS='7bd1a22544baccb7d4a12dbfa87b07b9'
with open(out+'/Content/Globals.flax','wb') as f: f.write(zlib.decompress(base64.b64decode('eNpzdgt342TABIxArLroYvX2M7tc9usuvLKTvXqFG0MOQyJDBYMrQx5DOkMmkExl0GNwB4rlAlkFYNlKID+HIZ8hCcjOYShmoCY4AHXXEiDhARUbbG5kgtL/KQAg/eeuHO1GNpMbTGsyKDFoMdgxMDOoAWk1BgUgnx2oox6i0MOJDUjyAwXVGLQZjBn0kSVPOAEApIlyTg==')))

asset('Config.json','OIDDA.OIDDAConfig',{'Metrics':[{'MetricName':'Health','Weight':1.0,'ThresholdMin':0.0,'ThresholdMax':100.0,'InverseLogic':True}],
    'Rules':[{'RuleName':'Less damage','Type':1,'Values':[{'TargetGlobal':'EnemyDamage','Value':{'Type':0,'FloatValue':5.0}}]}]})
asset('Group.json','OIDDA.OIDDAGroupConfig',{})
asset('Settings/OIDDASettings.json','OIDDA.OIDDASettings',{'GlobalType':0,'FolderName':'OIDDA','Global':GLOBALS,'Config':ID('Config.json'),'UpdateInterval':1.0,'EnableNetwork':True,'Competitive':a.competitive})
asset('Settings/Network.json',S+'NetworkSettings',{'MaxClients':100,'ProtocolVersion':1,'NetworkFPS':60.0,'Address':'127.0.0.1','Port':7777,'NetworkDriver':{'tls':'OIDDA.Network.OIDDATlsDriver','enet':'FlaxEngine.Networking.ENetDriver'}[a.driver]})
asset('Settings/Time.json',S+'TimeSettings',{'UpdateFPS':30.0,'PhysicsFPS':30.0,'DrawFPS':30.0})
for platform in ('Windows','Linux'): asset(f'Settings/{platform}.json',f'{S}{platform}PlatformSettings',{'WindowMode':0,'ScreenWidth':320,'ScreenHeight':200,'RunInBackground':True})
asset('Settings/Build.json',S+'BuildSettings',{'Presets':[{'Name':name,'Targets':[{'Name':name,'Output':'Output/'+name,'Platform':platform,'Mode':1}]} for name,platform in (('Windows',2),('Linux',6))]})
asset('GameSettings.json',S+'GameSettings',{'ProductName':'OIDDA Real Test','CompanyName':'OIDDA Scratch','FirstScene':ID('Real.scene'),'NoSplashScreen':True,'Time':ID('Settings/Time.json'),'Network':ID('Settings/Network.json'),
    'GameCooking':ID('Settings/Build.json'),'WindowsPlatform':ID('Settings/Windows.json'),'LinuxPlatform':ID('Settings/Linux.json'),'CustomSettings':{'OIDDASettings':ID('Settings/OIDDASettings.json')}})
scene=ID('Real.scene'); child=lambda name,kind,**v: {'ID':ID(name),'TypeName':kind,'ParentID':scene,**v}
write('Content/Real.scene',json.dumps({'ID':scene,'TypeName':'FlaxEngine.SceneAsset','EngineBuild':7015,'Data':[{'ID':scene,'TypeName':'FlaxEngine.Scene'},
    child('manager','OIDDA.OIDDAManager',V={'AdjustmentCooldown':0.0,'DebugMode':True,'MaxPlayers':16,'GroupConfig':ID('Group.json')}),
    child('sync','OIDDA.Network.OIDDANetworkSync',V={'ReplicateStateToAll':True,'OnlyOwnGroup':False,'GroupVisibility':1,'StateChannel':1,'SaveProfiles':True,'ReconnectGraceSeconds':60.0,'AllowClientMetrics':True,'MaxMetricViolations':0,
        'AllowedClientMetrics':[{'Name':'Health','Min':0.0,'Max':100.0},{'Name':'EnemyDamage','Min':0.0,'Max':100.0},{'Name':'aim','Min':0.0,'Max':1.0,'RequireVerification':True}]}),
    child('probe','Game.Probe',V={}),child('camera','FlaxEngine.Camera',Name='Camera')]},indent=1))
print(out)
