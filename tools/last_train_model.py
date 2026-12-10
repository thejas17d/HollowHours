# Last Train timing model (loop owner; docs/LOOP.md "Last Train tuning"). Run: python -I tools/last_train_model.py
# Train: v(t)=min(vmax, v0 + floor(t/iv)*step) km/h, brake 1.1 m/s^2.
import math
def run(D0, v0, step, iv, vmax, dec=1.1, dt=0.05):
    """returns T_latest: latest brake-engage time that still stops before the buffer (s), and dist/speed table"""
    t=0; d=D0; tab=[]
    while d>0:
        v=min(vmax, v0+math.floor(t/iv)*step)/3.6
        need=v*v/(2*dec)
        tab.append((t,d,v))
        if d<=need: return t, tab
        d-=v*dt; t+=dt
    return t, tab
def at(tab, T):
    for t,d,v in tab:
        if t>=T: return d,v
    return tab[-1][1], tab[-1][2]
# human timelines (seconds to brake ENGAGED, i.e. after the hold completes)
# solo: wake 20 (objective at 9) -> tries cab brake first (no power) -> breaker car 2 -> hit by sparks once (solo self-revive)
#       -> car 6 handle -> escape -> car 5 handle -> escape -> run to cab -> 6 s hold
solo_real = dict(
  orient_and_try_cab=30, back_to_breaker_find=13, spark_hit_selfrevive=13, breaker_retry_hold=7,
  read_pa_lcd=3, run_to_car6_find_handle=23, countdown_escape_watch=9.5, car5_handle=6.5, separation5=7.5,
  read_brake_pa=3, run_to_cab=19, solo_hold=6)
solo_slow = dict(solo_real, orient_and_try_cab=38, back_to_breaker_find=18, spark_hit_selfrevive=16, breaker_retry_hold=9,
  run_to_car6_find_handle=30, countdown_escape_watch=11, car5_handle=9, run_to_cab=24, read_pa_lcd=5, read_brake_pa=5)
solo_clean = dict(solo_real, orient_and_try_cab=24, spark_hit_selfrevive=0, breaker_retry_hold=6, run_to_car6_find_handle=19, run_to_cab=17)
expert = dict(orient_and_try_cab=6, back_to_breaker_find=4, spark_hit_selfrevive=0, breaker_retry_hold=4.5, read_pa_lcd=0,
  run_to_car6_find_handle=16, countdown_escape_watch=7.5, car5_handle=4, separation5=7.5, read_brake_pa=0, run_to_cab=17, solo_hold=6)
# 4 players (first attempt): breaker by one (others scatter), one revive (4 s + walk), uncouple by a runner already near car 6,
# two-handed brake: overlap 4 s needs coordination (~6-10 s of "who goes where" + 4 s overlap)
team4 = dict(orient=22, breaker=14, revive_detour=8, pa=3, runner_car6=12, sep6=9.5, car5=6, sep5=7.5, brake_pa=3,
  to_ends_and_coordinate=20, overlap=4)
cfgs = {
 "wave1 (9000, 95, +1/15s, 125)": (9000,95,1,15,125),
 "tuned (7400, 95, +1/8s, 125)": (7400,95,1,8,125),
 "tuned (7200, 95, +1/8s, 125)": (7200,95,1,8,125),
 "tuned (7300, 95, +1/8s, 125)": (7300,95,1,8,125),
}
tl = {k: sum(v.values()) for k,v in dict(solo_real=solo_real, solo_slow=solo_slow, solo_clean=solo_clean, expert=expert, team4=team4).items()}
print("engage times:", {k: round(v,1) for k,v in tl.items()})
for name,c in cfgs.items():
    T, tab = run(*c)
    print(f"\n{name}: latest engage {T:.0f}s ({T//60:.0f}:{T%60:02.0f})")
    for k,v in tl.items():
        d,s = at(tab, v)
        print(f"   {k:11s} engage {v:5.1f}s  spare {T-v:6.1f}s  at {d/1000:4.2f} km left, {s*3.6:5.1f} km/h")
