#include <initializer_list>
#include "gate.cpp"
#include <cassert>
#include <cstdio>
int main() {
    Ticket t{1,2,3,1,100,7}, pending=t;
    assert(!redeem(&pending,&t,101,0));
    assert(!redeem(&pending,&t,101,1));
    pending=t;
    assert(!redeem(&pending,&t,30100,1));
    pending=t;
    assert(redeem(&pending,&t,30099,1));
    assert(!redeem(&pending,&t,30099,1));
    for(auto field : {&Ticket::epoch,&Ticket::frame,&Ticket::window,&Ticket::control,&Ticket::issued,&Ticket::serial}) {
        auto changed=t;
        ++(changed.*field);
        pending=t;
        assert(!redeem(&pending,&changed,101,1));
        assert(!redeem(&pending,&t,101,1));
    }
    for(int i=0;i<10000;i++) {
        pending=t;
        assert(!redeem(&pending,nullptr,101,1));
        assert(!redeem(&pending,&t,102,1));
    }
    puts("D1/D2 native ticket assertions passed, including 10000 revoked replays");
}
