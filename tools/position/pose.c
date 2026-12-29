// Read-only B3110 6.3.3 arm64 tracking ABI. No vendor code is bundled.
extern void *CreateClient(void);
extern int GetHandState(void *, int side, void *state);
extern int GetControllerData(void *, long timeNs, void *left, void *right, void *resetLeft, void *resetRight);
extern int GetHeadTrackingData(void *, long timeNs, void *head, int poseType);
extern void *createControllerClient(void);
extern int GetControllerKeyData(void *, void *data);

typedef struct {
    long time;
    double xyz[3]; // millimetres in the reset tracking space
    double orientation[4];
    unsigned char reserved;
    unsigned char confidence; // global pose byte 0x41 used by PhyController
    unsigned char padding[14];
    unsigned char flags;
    unsigned char tail[31];
} Controller;
typedef struct {
    unsigned short active;
    unsigned short padding;
    float orientation[4];
    float xyz[3]; // root position, metres
    unsigned char jointsAndGestures[1128];
    double prediction, capture;
} Hand;
_Static_assert(sizeof(Controller)==112 && sizeof(Hand)==1176, "Tracking ABI");
typedef struct { Controller pose; unsigned char extra[256]; } Result;
_Static_assert(sizeof(Result)==368, "Controller result ABI");

typedef struct {
    int side; // left 1, right 2
    int pressed[7]; // home, app, X/A, Y/B, grip, stick click, trigger
    int touched[4]; // X/A, Y/B, stick, trigger
    int thumbRest;
    unsigned char analogAndStatus[28];
} Buttons;
_Static_assert(sizeof(Buttons)==80, "Button ABI");

static void *client, *controllerClient;
static Hand hand[2];
static Result original[2], ctrl[2];
static Controller head; // Head uses the same layout but reports metres.
static int handResult[2];
static int headResult;

int Java_dev_inputdock_position_PositionProvider_buttons(void *env, void *type, int side) {
    if (!controllerClient) controllerClient=createControllerClient();
    if (!controllerClient || side<0 || side>1) return -1;
    Buttons data = {.side = side+1};
    if (GetControllerKeyData(controllerClient,&data)!=0 || data.side!=side+1) return -1;
    int bits=0;
    for(int i=0;i<7;i++) if(data.pressed[i]==1) bits |= 1<<i;
    for(int i=0;i<4;i++) if(data.touched[i]==1) bits |= 1<<(7+i);
    return bits;
}

// Called sequentially by the provider worker. No raw position leaves the APK.
int Java_dev_inputdock_position_PositionProvider_sample(void *env, void *type, long now) {
    if (!client) client=CreateClient();
    if (!client) return -100;
    headResult = GetHeadTrackingData(client,now,&head,0);
    int result = GetControllerData(client, now, original, original+1, ctrl, ctrl+1);
    for (int i=0; i<2; ++i) handResult[i] = GetHandState(client,i,hand+i);
    return result;
}

double Java_dev_inputdock_position_PositionProvider_value(void *env, void *type, int side, int index) {
    if (side<0 || side>1) return -1;
    const Hand *h = hand + side;
    const Controller *c = &ctrl[side].pose;
    switch (index) {
        case 0: return handResult[side];
        case 1: return h->active;
        case 2: return h->capture;
        case 3: return c->flags;
        case 4: return c->time;
        case 5: case 6: case 7: return c->xyz[index-5];
        case 8: case 9: case 10: return h->xyz[index-8];
        case 11: return headResult==0 ? head.time : -1;
        case 12: case 13: case 14: return head.xyz[index-12];
        case 15: return original[side].pose.confidence;
        default: return -1;
    }
}
